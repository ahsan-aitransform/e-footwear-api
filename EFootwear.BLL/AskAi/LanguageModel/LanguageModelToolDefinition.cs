namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>A tool offered to the model. <paramref name="ParametersJsonSchema"/> is the JSON schema of its arguments.</summary>
public sealed record LanguageModelToolDefinition(string Name, string Description, string ParametersJsonSchema);
