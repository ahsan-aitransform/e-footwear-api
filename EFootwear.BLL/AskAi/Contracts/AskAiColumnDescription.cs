namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>A column of an ask_ai view, with its comment from migration 1532.</summary>
public sealed record AskAiColumnDescription(string Name, string Type, string? About);
