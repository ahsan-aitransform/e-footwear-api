using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using EFootwear.BLL.Abstractions;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.Contracts;
using EFootwear.BLL.AskAi.LanguageModel;
using EFootwear.Domain.AskAi;
using Microsoft.Extensions.Logging;

namespace EFootwear.BLL.AskAi.Services;

/// <summary>
/// Ask AI: a person asks about the business in plain words; a language model reads the list of ask_ai views, writes read-only SQL, gets the rows
/// back and answers from them. The model never touches the database itself: every query goes through <see cref="AskAiSqlGuard"/> and
/// <see cref="IAskAiDataReader"/> (read-only login, company and store row-level security of the person asking). Every question is logged with the
/// queries that ran, and each person may ask <see cref="AskAiRules.MaximumQuestionsPerHour"/> questions an hour.
/// </summary>
public sealed class AskAiService(
    IAskAiLanguageModelClient languageModelClient,
    IAskAiDataReader dataReader,
    IAskAiRepository repository,
    IUnitOfWork unitOfWork,
    IDateTimeProvider dateTimeProvider,
    ICurrentUser currentUser,
    ILogger<AskAiService> logger)
{
    private const int MaximumOutputTokens = 2_048;
    private const int MaximumToolCallRetries = 2;

    private static readonly JsonSerializerOptions LogJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public bool IsConfigured => languageModelClient.IsConfigured && dataReader.IsConfigured;

    public async Task<AskAiStatusResponse> GetStatusAsync(CancellationToken cancellationToken)
    {
        var asked = await CountQuestionsInTheLastHourAsync(cancellationToken);
        return new AskAiStatusResponse(IsConfigured, languageModelClient.ModelName, Math.Max(0, AskAiRules.MaximumQuestionsPerHour - asked));
    }

    /// <summary>Checked before the answer starts streaming, so the API can still answer 503 or 429.</summary>
    public async Task<AskAiAvailability> GetAvailabilityAsync(AskAiQuestionRequest request, CancellationToken cancellationToken)
    {
        AskAiRules.EnsureQuestionIsValid(request.Question, request.History?.Count ?? 0);
        if (!IsConfigured) return AskAiAvailability.NotConfigured;
        return await CountQuestionsInTheLastHourAsync(cancellationToken) >= AskAiRules.MaximumQuestionsPerHour
            ? AskAiAvailability.HourlyLimitReached
            : AskAiAvailability.Ready;
    }

    /// <summary>
    /// Answers the question as a stream of events; the last one is Done or Error. Stopping the enumeration (the person pressed Stop or left)
    /// cancels the model and the queries; the question is still logged.
    /// </summary>
    public async IAsyncEnumerable<AskAiStreamEvent> AskAsync(
        AskAiQuestionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // An iterator cannot yield inside try/catch, so the work runs separately and hands its events over a channel.
        var channel = Channel.CreateUnbounded<AskAiStreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var work = AnswerAndLogAsync(request, channel.Writer, cancellationToken);
        try
        {
            await foreach (var streamEvent in channel.Reader.ReadAllAsync(CancellationToken.None))
                yield return streamEvent;
        }
        finally
        {
            await work;
        }
    }

    private async Task AnswerAndLogAsync(AskAiQuestionRequest request, ChannelWriter<AskAiStreamEvent> writer, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var question = request.Question.Trim();
        var steps = new List<AskAiStepResponse>();
        var outcome = new AnswerOutcome();
        try
        {
            await AnswerAsync(request, question, steps, outcome, writer, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome.Status = AskAiQuestionStatusCodes.Stopped;
        }
        catch (LanguageModelException exception)
        {
            var (status, code, message) = exception.Kind switch
            {
                LanguageModelErrorKind.RateLimited => (AskAiQuestionStatusCodes.LimitReached, AskAiStreamErrorCodes.ProviderLimitReached,
                    "The free AI limit was reached. Try again in a minute."),
                LanguageModelErrorKind.InvalidKey => (AskAiQuestionStatusCodes.Failed, AskAiStreamErrorCodes.ConfigurationProblem,
                    "The AI key on the server is not valid. Ask the administrator to check the Ask AI settings."),
                LanguageModelErrorKind.ModelNotFound => (AskAiQuestionStatusCodes.Failed, AskAiStreamErrorCodes.ConfigurationProblem,
                    $"The AI model \"{languageModelClient.ModelName}\" is not available (the provider may have retired it). Ask the administrator to choose another."),
                LanguageModelErrorKind.Unreachable => (AskAiQuestionStatusCodes.Failed, AskAiStreamErrorCodes.Failed,
                    "The AI service could not be reached. Check the internet connection and try again."),
                _ => (AskAiQuestionStatusCodes.Failed, AskAiStreamErrorCodes.Failed, "Something went wrong while answering. Please try again."),
            };
            if (exception.Kind is not LanguageModelErrorKind.RateLimited)
                logger.LogWarning(exception, "Ask AI: the language model failed ({Kind})", exception.Kind);
            outcome.Status = status;
            outcome.ErrorMessage = message;
            await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Error, Code: code, Text: message), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Ask AI: answering failed");
            outcome.Status = AskAiQuestionStatusCodes.Failed;
            outcome.ErrorMessage = "Something went wrong while answering. Please try again.";
            await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Error, Code: AskAiStreamErrorCodes.Failed, Text: outcome.ErrorMessage),
                CancellationToken.None);
        }
        finally
        {
            writer.TryComplete();
        }

        await LogAsync(question, steps, outcome, (int)stopwatch.ElapsedMilliseconds);
    }

    private async Task AnswerAsync(AskAiQuestionRequest request, string question, List<AskAiStepResponse> steps, AnswerOutcome outcome,
        ChannelWriter<AskAiStreamEvent> writer, CancellationToken cancellationToken)
    {
        await writer.WriteAsync(Progress(AskAiProgressCodes.Thinking), cancellationToken);

        var timeZone = await repository.GetCompanyTimeZoneAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);   // nothing to save: ends the read so no transaction stays open while the model works
        var schemaOverview = await dataReader.GetSchemaOverviewAsync(cancellationToken);
        var toolbox = new AskAiToolbox(dataReader, timeZone);

        var messages = new List<LanguageModelMessage>
        {
            new(LanguageModelRoles.System, AskAiInstructions.Build(schemaOverview, CompanyToday(timeZone), request.LanguageCode)),
        };
        foreach (var turn in request.History ?? [])
        {
            messages.Add(new(LanguageModelRoles.User, turn.Question));
            messages.Add(new(LanguageModelRoles.Assistant, Shorten(turn.Answer, AskAiRules.ConversationAnswerMaximumLength)));
        }
        messages.Add(new(LanguageModelRoles.User, question));

        var toolCallRetries = 0;
        var waitedSeconds = 0;
        for (var call = 0; call < AskAiRules.MaximumModelCallsPerQuestion; call++)
        {
            if (call > 0) await writer.WriteAsync(Progress(AskAiProgressCodes.Thinking), cancellationToken);
            var mayCallTools = call < AskAiRules.MaximumModelCallsPerQuestion - 1;
            var text = new StringBuilder();
            var toolCalls = new SortedDictionary<int, ToolCallBuilder>();
            try
            {
                await foreach (var update in languageModelClient.StreamChatAsync(
                                   new LanguageModelChatRequest(messages, AskAiToolbox.Definitions, mayCallTools, MaximumOutputTokens), cancellationToken))
                {
                    if (update.TotalTokens is { } tokens) outcome.TotalTokens += tokens;
                    if (update.TextDelta is { Length: > 0 } delta)
                    {
                        text.Append(delta);
                        if (toolCalls.Count == 0) await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Text, Text: delta), cancellationToken);
                    }
                    if (update.ToolCallDelta is { } toolCallDelta)
                    {
                        if (!toolCalls.TryGetValue(toolCallDelta.Index, out var builder))
                            toolCalls[toolCallDelta.Index] = builder = new ToolCallBuilder();
                        builder.Add(toolCallDelta);
                    }
                }
            }
            catch (LanguageModelException exception) when (exception.Kind == LanguageModelErrorKind.ToolCallRejected && toolCallRetries < MaximumToolCallRetries)
            {
                toolCallRetries++;
                if (text.Length > 0) await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Reset), cancellationToken);
                messages.Add(new(LanguageModelRoles.User, "Your last tool call was malformed. Call the tool again with valid JSON arguments."));
                continue;
            }
            catch (LanguageModelException exception) when (exception.Kind == LanguageModelErrorKind.RateLimited
                                                           && (exception.RetryAfterSeconds ?? 10) is var wait
                                                           && wait <= AskAiRules.MaximumRateLimitWaitSeconds
                                                           && waitedSeconds + wait <= AskAiRules.MaximumTotalRateLimitWaitSeconds)
            {
                // Free tiers limit tokens per minute: wait as long as the provider says, then ask again.
                var waitSeconds = exception.RetryAfterSeconds ?? 10;
                waitedSeconds += waitSeconds;
                if (text.Length > 0) await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Reset), cancellationToken);
                await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Status, Code: AskAiProgressCodes.WaitingForProviderLimit,
                    WaitSeconds: waitSeconds), cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken);
                call--;
                continue;
            }

            if (toolCalls.Count == 0)
            {
                var answer = PersonalDataMasker.Mask(text.ToString().Trim());
                if (answer.Length == 0) answer = "I couldn't find an answer to that.";
                outcome.Status = AskAiQuestionStatusCodes.Answered;
                outcome.Answer = answer;
                await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Done, Answer: answer, TotalTokens: outcome.TotalTokens),
                    cancellationToken);
                return;
            }

            // The model went on to use tools: whatever it wrote first was not the answer.
            if (text.Length > 0) await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Reset), cancellationToken);
            var calls = toolCalls.Select(pair => pair.Value.Build($"call_{call}_{pair.Key}")).ToList();
            messages.Add(new(LanguageModelRoles.Assistant, text.Length > 0 ? text.ToString() : null, calls));
            foreach (var toolCall in calls)
            {
                await writer.WriteAsync(Progress(toolCall.Name == AskAiToolbox.RunSqlToolName ? AskAiProgressCodes.RunningQuery : AskAiProgressCodes.ReadingTable),
                    cancellationToken);
                var toolOutcome = await toolbox.RunAsync(toolCall, cancellationToken);
                steps.Add(toolOutcome.Step);
                await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Step, Step: toolOutcome.Step), cancellationToken);
                messages.Add(new(LanguageModelRoles.Tool, toolOutcome.ResultForModel, ToolCallId: toolCall.Id));
            }
        }

        outcome.Status = AskAiQuestionStatusCodes.Failed;
        outcome.ErrorMessage = "That needed too many steps. Try a simpler or more specific question.";
        await writer.WriteAsync(new AskAiStreamEvent(AskAiStreamEventTypes.Error, Code: AskAiStreamErrorCodes.TooManySteps, Text: outcome.ErrorMessage),
            cancellationToken);
    }

    private async Task LogAsync(string question, List<AskAiStepResponse> steps, AnswerOutcome outcome, int durationMilliseconds)
    {
        // The rows are never logged: only which tool ran with which table or SQL, and how it went.
        var stepsJson = JsonSerializer.Serialize(steps.Select(step => new
        {
            step.Tool, step.TableName, step.Sql, step.Succeeded, step.RowCount, step.DurationMilliseconds, step.ErrorMessage,
        }), LogJson);
        try
        {
            await repository.AddQuestionAsync(new AskAiQuestionLogEntry(
                Shorten(question, AskAiRules.QuestionMaximumLength), outcome.Answer, stepsJson, outcome.Status, outcome.ErrorMessage,
                languageModelClient.ModelName, outcome.TotalTokens == 0 ? null : outcome.TotalTokens, durationMilliseconds), CancellationToken.None);
            await unitOfWork.CommitAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Ask AI: the question of user {UserId} could not be logged", currentUser.UserId);
        }
    }

    private async Task<int> CountQuestionsInTheLastHourAsync(CancellationToken cancellationToken)
    {
        var count = await repository.CountQuestionsOfCurrentUserSinceAsync(dateTimeProvider.UtcNow.AddHours(-1), cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return count;
    }

    private DateOnly CompanyToday(string timeZone)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(dateTimeProvider.UtcNow, zone).DateTime);
    }

    private static AskAiStreamEvent Progress(string code) => new(AskAiStreamEventTypes.Status, Code: code);

    private static string Shorten(string text, int maximumLength) => text.Length <= maximumLength ? text : text[..maximumLength];

    private sealed class AnswerOutcome
    {
        public string Status { get; set; } = AskAiQuestionStatusCodes.Failed;
        public string? Answer { get; set; }
        public string? ErrorMessage { get; set; }
        public int TotalTokens { get; set; }
    }

    private sealed class ToolCallBuilder
    {
        private readonly StringBuilder _arguments = new();
        private string _id = "";
        private string _name = "";

        public void Add(LanguageModelToolCallDelta delta)
        {
            if (!string.IsNullOrEmpty(delta.Id)) _id = delta.Id;
            if (!string.IsNullOrEmpty(delta.Name)) _name += delta.Name;
            if (!string.IsNullOrEmpty(delta.ArgumentsDelta)) _arguments.Append(delta.ArgumentsDelta);
        }

        public LanguageModelToolCall Build(string fallbackId) =>
            new(_id.Length > 0 ? _id : fallbackId, _name, _arguments.Length > 0 ? _arguments.ToString() : "{}");
    }
}
