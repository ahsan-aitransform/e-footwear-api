namespace EFootwear.Domain.AskAi;

/// <summary>How a question ended, as stored in rpt.ask_ai_questions.status (migration 1532).</summary>
public static class AskAiQuestionStatusCodes
{
    public const string Answered = "ANSWERED";
    public const string Failed = "FAILED";

    /// <summary>The language model provider's rate limit (free tier) stopped the question.</summary>
    public const string LimitReached = "LIMIT_REACHED";

    /// <summary>The person pressed Stop or closed the page.</summary>
    public const string Stopped = "STOPPED";
}
