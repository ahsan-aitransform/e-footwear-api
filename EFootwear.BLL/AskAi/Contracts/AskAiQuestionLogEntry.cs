namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>
/// One row of rpt.ask_ai_questions. <paramref name="StepsJson"/> holds the tools used and the SQL that ran, never the rows that came back.
/// <paramref name="Status"/> is one of <c>AskAiQuestionStatusCodes</c>.
/// </summary>
public sealed record AskAiQuestionLogEntry(
    string Question,
    string? Answer,
    string StepsJson,
    string Status,
    string? ErrorMessage,
    string ModelName,
    int? TotalTokens,
    int DurationMilliseconds);
