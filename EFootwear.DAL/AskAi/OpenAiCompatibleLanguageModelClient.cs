using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.LanguageModel;

namespace EFootwear.DAL.AskAi;

/// <summary>
/// Talks to any OpenAI-compatible chat completions API (Groq by default) with plain HTTP and server-sent events: no SDK package is needed.
/// The answer is streamed; tool calls arrive in pieces that the caller puts together by index.
/// </summary>
public sealed class OpenAiCompatibleLanguageModelClient(AskAiSettings settings) : IAskAiLanguageModelClient, IDisposable
{
    private const string ServerSentEventDataPrefix = "data:";
    private const string ServerSentEventEndMarker = "[DONE]";
    private const double Temperature = 0.1;

    private readonly HttpClient _httpClient = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(90),
    };

    public bool IsConfigured => settings.ApiKey is not null;

    public string ModelName => settings.Model;

    public async IAsyncEnumerable<LanguageModelStreamUpdate> StreamChatAsync(
        LanguageModelChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, settings.ProviderBaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(BuildRequestBody(request), Encoding.UTF8, "application/json"),
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new LanguageModelException(LanguageModelErrorKind.Unreachable, "The language model provider could not be reached.", innerException: exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LanguageModelException(LanguageModelErrorKind.Unreachable, "The language model provider did not answer in time.", innerException: exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw await ToExceptionAsync(response, cancellationToken);

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var lines = new StreamReader(body, Encoding.UTF8);
            while (await lines.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!line.StartsWith(ServerSentEventDataPrefix, StringComparison.Ordinal)) continue;
                var data = line[ServerSentEventDataPrefix.Length..].Trim();
                if (data == ServerSentEventEndMarker) yield break;
                foreach (var update in ParseChunk(data)) yield return update;
            }
        }
    }

    private string BuildRequestBody(LanguageModelChatRequest request)
    {
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["messages"] = new JsonArray(request.Messages.Select(ToJson).ToArray<JsonNode?>()),
            ["tools"] = new JsonArray(request.Tools.Select(tool => (JsonNode?)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.ParametersJsonSchema),
                },
            }).ToArray()),
            ["tool_choice"] = request.MayCallTools ? "auto" : "none",
            ["temperature"] = Temperature,
            ["max_completion_tokens"] = request.MaximumOutputTokens,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        // gpt-oss models "think" before answering; low keeps that, and the tokens a free tier counts, small.
        if (settings.Model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase)) body["reasoning_effort"] = "low";
        return body.ToJsonString();
    }

    private static JsonObject ToJson(LanguageModelMessage message)
    {
        var json = new JsonObject { ["role"] = message.Role, ["content"] = message.Content };
        if (message.ToolCalls is { Count: > 0 } toolCalls)
            json["tool_calls"] = new JsonArray(toolCalls.Select(call => (JsonNode?)new JsonObject
            {
                ["id"] = call.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson },
            }).ToArray());
        if (message.ToolCallId is not null) json["tool_call_id"] = message.ToolCallId;
        return json;
    }

    private static IEnumerable<LanguageModelStreamUpdate> ParseChunk(string data)
    {
        JsonElement chunk;
        try
        {
            chunk = JsonDocument.Parse(data).RootElement;
        }
        catch (JsonException)
        {
            yield break;
        }

        if (chunk.TryGetProperty("error", out var error))
        {
            var message = error.TryGetProperty("message", out var text) ? text.GetString() ?? "" : error.ToString();
            var kind = message.Contains("tool_use_failed", StringComparison.OrdinalIgnoreCase) || message.Contains("tool call", StringComparison.OrdinalIgnoreCase)
                ? LanguageModelErrorKind.ToolCallRejected
                : LanguageModelErrorKind.Failed;
            throw new LanguageModelException(kind, message);
        }

        // Groq puts the usage in "x_groq", OpenAI at the top level; either comes once, on the last chunk.
        foreach (var usageHolder in new[] { chunk, chunk.TryGetProperty("x_groq", out var groq) ? groq : default })
        {
            if (usageHolder.ValueKind == JsonValueKind.Object && usageHolder.TryGetProperty("usage", out var usage)
                && usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("total_tokens", out var total) && total.TryGetInt32(out var tokens))
            {
                yield return new LanguageModelStreamUpdate(TotalTokens: tokens);
                break;
            }
        }

        if (!chunk.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) yield break;
        if (!choices[0].TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) yield break;

        if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } textDelta)
            yield return new LanguageModelStreamUpdate(TextDelta: textDelta);

        if (!delta.TryGetProperty("tool_calls", out var toolCalls) || toolCalls.ValueKind != JsonValueKind.Array) yield break;
        foreach (var toolCall in toolCalls.EnumerateArray())
        {
            var index = toolCall.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var value) ? value : 0;
            var function = toolCall.TryGetProperty("function", out var functionElement) ? functionElement : default;
            yield return new LanguageModelStreamUpdate(ToolCallDelta: new LanguageModelToolCallDelta(
                index,
                StringOrNull(toolCall, "id"),
                function.ValueKind == JsonValueKind.Object ? StringOrNull(function, "name") : null,
                function.ValueKind == JsonValueKind.Object ? StringOrNull(function, "arguments") : null));
        }
    }

    private static string? StringOrNull(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<LanguageModelException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = $"The provider answered {(int)response.StatusCode}: {(body.Length > 300 ? body[..300] : body)}";
        return response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => new LanguageModelException(LanguageModelErrorKind.RateLimited, message, RetryAfterSeconds(response)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new LanguageModelException(LanguageModelErrorKind.InvalidKey, message),
            HttpStatusCode.NotFound => new LanguageModelException(LanguageModelErrorKind.ModelNotFound, message),
            HttpStatusCode.BadRequest when body.Contains("tool_use_failed", StringComparison.OrdinalIgnoreCase)
                                           || body.Contains("tool call validation", StringComparison.OrdinalIgnoreCase)
                => new LanguageModelException(LanguageModelErrorKind.ToolCallRejected, message),
            HttpStatusCode.BadRequest when body.Contains("model_not_found", StringComparison.OrdinalIgnoreCase) || body.Contains("decommissioned", StringComparison.OrdinalIgnoreCase)
                => new LanguageModelException(LanguageModelErrorKind.ModelNotFound, message),
            >= HttpStatusCode.InternalServerError => new LanguageModelException(LanguageModelErrorKind.Unreachable, message),
            _ => new LanguageModelException(LanguageModelErrorKind.Failed, message),
        };
    }

    private static int? RetryAfterSeconds(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta) return Math.Max(1, (int)Math.Ceiling(delta.TotalSeconds));
        if (response.Headers.RetryAfter?.Date is { } date) return Math.Max(1, (int)Math.Ceiling((date - DateTimeOffset.UtcNow).TotalSeconds));
        return null;
    }

    public void Dispose() => _httpClient.Dispose();
}
