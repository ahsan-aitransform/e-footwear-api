namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>One tool the model used while answering: the table it read or the SQL it ran, and what came back.</summary>
public sealed record AskAiStepResponse(
    string Tool,
    string? TableName,
    string? Sql,
    bool Succeeded,
    int? RowCount,
    long DurationMilliseconds,
    string? ErrorMessage,
    AskAiResultPreview? Preview);
