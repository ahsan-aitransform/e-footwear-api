namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>What describe_table answers: the view's comment, its columns and a few sample rows.</summary>
public sealed record AskAiTableDescription(string TableName, string? About, IReadOnlyList<AskAiColumnDescription> Columns, AskAiQueryResult SampleRows);
