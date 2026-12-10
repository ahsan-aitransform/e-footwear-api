namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>A tool the model asked to run, with its arguments as the JSON text the model wrote.</summary>
public sealed record LanguageModelToolCall(string Id, string Name, string ArgumentsJson);
