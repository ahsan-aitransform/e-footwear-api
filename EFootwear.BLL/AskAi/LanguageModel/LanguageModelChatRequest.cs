namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>One call to the language model. With <paramref name="MayCallTools"/> false the model must answer in text.</summary>
public sealed record LanguageModelChatRequest(
    IReadOnlyList<LanguageModelMessage> Messages,
    IReadOnlyList<LanguageModelToolDefinition> Tools,
    bool MayCallTools,
    int MaximumOutputTokens);
