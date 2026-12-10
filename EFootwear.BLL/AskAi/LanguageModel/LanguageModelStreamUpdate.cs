namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>One streamed piece of the model's answer: some text, a piece of a tool call, or (at the end) the tokens used.</summary>
public sealed record LanguageModelStreamUpdate(
    string? TextDelta = null,
    LanguageModelToolCallDelta? ToolCallDelta = null,
    int? TotalTokens = null);
