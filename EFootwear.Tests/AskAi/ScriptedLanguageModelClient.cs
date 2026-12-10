using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.LanguageModel;

namespace EFootwear.Tests.AskAi;

/// <summary>
/// A stand-in for the language model provider: each call takes the next scripted reply (text, tool calls or an error) and remembers the
/// messages it was sent, so a test can check what the model would have seen.
/// </summary>
public sealed class ScriptedLanguageModelClient : IAskAiLanguageModelClient
{
    private readonly ConcurrentQueue<Func<IReadOnlyList<LanguageModelStreamUpdate>>> _replies = new();

    public bool IsConfigured => true;
    public string ModelName => "scripted-test-model";
    public ConcurrentQueue<LanguageModelChatRequest> Requests { get; } = new();

    public ScriptedLanguageModelClient RepliesWithSql(params string[] sqlQueries)
    {
        _replies.Enqueue(() => sqlQueries.Select((sql, index) => new LanguageModelStreamUpdate(ToolCallDelta: new LanguageModelToolCallDelta(
            index, $"call_{Guid.NewGuid():N}", "run_sql", System.Text.Json.JsonSerializer.Serialize(new { sql })))).ToList());
        return this;
    }

    public ScriptedLanguageModelClient RepliesWithText(string text)
    {
        _replies.Enqueue(() => [new LanguageModelStreamUpdate(TextDelta: text), new LanguageModelStreamUpdate(TotalTokens: 42)]);
        return this;
    }

    public ScriptedLanguageModelClient Fails(LanguageModelErrorKind kind, int? retryAfterSeconds = null)
    {
        _replies.Enqueue(() => throw new LanguageModelException(kind, "scripted failure", retryAfterSeconds));
        return this;
    }

    public async IAsyncEnumerable<LanguageModelStreamUpdate> StreamChatAsync(
        LanguageModelChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Requests.Enqueue(request with { Messages = request.Messages.ToList() });
        if (!_replies.TryDequeue(out var reply)) throw new InvalidOperationException("The test did not script this call to the model.");
        foreach (var update in reply())
        {
            await Task.Yield();
            yield return update;
        }
    }
}
