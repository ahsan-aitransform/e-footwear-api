using EFootwear.Domain.Common;

namespace EFootwear.Domain.AskAi;

/// <summary>
/// Limits of Ask AI (migration 1532). The question limits catch mistakes and abuse; the query and size limits keep the language model's
/// tokens (free tiers allow a few thousand per minute) and the database work of one question small.
/// </summary>
public static class AskAiRules
{
    public const int QuestionMinimumLength = 3;
    public const int QuestionMaximumLength = 500;

    /// <summary>Earlier questions and answers sent along, so "compare those two" works.</summary>
    public const int MaximumConversationTurns = 4;
    public const int ConversationAnswerMaximumLength = 4_000;

    /// <summary>Calls to the language model for one question (each tool round is one call).</summary>
    public const int MaximumModelCallsPerQuestion = 10;

    /// <summary>Per person and hour, counted from the log.</summary>
    public const int MaximumQuestionsPerHour = 30;

    public const int MaximumSqlLength = 4_000;
    public const int MaximumRowsReturned = 500;
    public const int RowsShownToModel = 50;
    public const int RowsShownInAnswer = 20;
    public const int MaximumCellLength = 200;
    public const int MaximumToolResultLength = 12_000;
    public const int QueryTimeoutSeconds = 5;

    /// <summary>Longest single wait for the provider's rate limit, and the most waiting for one question.</summary>
    public const int MaximumRateLimitWaitSeconds = 40;
    public const int MaximumTotalRateLimitWaitSeconds = 90;

    public static void EnsureQuestionIsValid(string? question, int conversationTurnCount)
    {
        var length = question?.Trim().Length ?? 0;
        if (length is < QuestionMinimumLength or > QuestionMaximumLength)
            throw new DomainException(ErrorKind.Validation,
                $"Write a question of {QuestionMinimumLength} to {QuestionMaximumLength} characters.");
        if (conversationTurnCount > MaximumConversationTurns)
            throw new DomainException(ErrorKind.Validation, $"Send at most {MaximumConversationTurns} earlier questions.");
    }
}
