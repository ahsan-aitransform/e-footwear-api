namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>The first rows of a query, shown under "How I got this" so the person can check the answer.</summary>
public sealed record AskAiResultPreview(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);
