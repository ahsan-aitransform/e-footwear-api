namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>
/// One message of the conversation with the language model. An assistant message may carry <paramref name="ToolCalls"/>; a tool message answers
/// one of them (<paramref name="ToolCallId"/>).
/// </summary>
public sealed record LanguageModelMessage(
    string Role,
    string? Content,
    IReadOnlyList<LanguageModelToolCall>? ToolCalls = null,
    string? ToolCallId = null);
