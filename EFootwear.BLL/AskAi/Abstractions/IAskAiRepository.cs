using EFootwear.BLL.AskAi.Contracts;

namespace EFootwear.BLL.AskAi.Abstractions;

/// <summary>The Ask AI log (rpt.ask_ai_questions) and the company's clock, through the application's own database session.</summary>
public interface IAskAiRepository
{
    /// <summary>Questions the current person asked since that moment.</summary>
    Task<int> CountQuestionsOfCurrentUserSinceAsync(DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>The IANA time zone of the company (platform.companies.timezone).</summary>
    Task<string> GetCompanyTimeZoneAsync(CancellationToken cancellationToken);

    Task AddQuestionAsync(AskAiQuestionLogEntry entry, CancellationToken cancellationToken);
}
