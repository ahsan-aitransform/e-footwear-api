namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>Rows read for Ask AI. Cells are null, strings, numbers or booleans; dates and times are already text in the company's time zone.</summary>
public sealed record AskAiQueryResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);
