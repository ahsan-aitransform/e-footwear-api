namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>A piece of a tool call while it streams in. Pieces with the same <paramref name="Index"/> belong to one call.</summary>
public sealed record LanguageModelToolCallDelta(int Index, string? Id, string? Name, string? ArgumentsDelta);
