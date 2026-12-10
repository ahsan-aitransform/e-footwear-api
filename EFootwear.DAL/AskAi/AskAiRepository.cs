using EFootwear.BLL.Abstractions;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.Contracts;
using EFootwear.DAL.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.AskAi;

/// <summary>The Ask AI log rpt.ask_ai_questions (migration 1532) and the company's time zone, through the application's own session.</summary>
public sealed class AskAiRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IAskAiRepository
{
    public async Task<int> CountQuestionsOfCurrentUserSinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var userId = currentUser.UserId;
        return await databaseContext.Database.SqlQuery<int>($"""
            select count(*)::int as "Value" from rpt.ask_ai_questions
             where company_id = {companyId} and user_id = {userId} and created_at >= {since}
            """).SingleAsync(cancellationToken);
    }

    public async Task<string> GetCompanyTimeZoneAsync(CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        return await databaseContext.Database.SqlQuery<string>($"""
            select timezone as "Value" from platform.companies where id = {companyId}
            """).SingleAsync(cancellationToken);
    }

    public async Task AddQuestionAsync(AskAiQuestionLogEntry entry, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var userId = currentUser.UserId;
        await databaseContext.Database.ExecuteSqlAsync($"""
            insert into rpt.ask_ai_questions
                   (company_id, user_id, question, answer, steps, status, error_message, model, total_tokens, duration_milliseconds)
            values ({companyId}, {userId}, {entry.Question}, {entry.Answer}, cast({entry.StepsJson} as jsonb), {entry.Status}, {entry.ErrorMessage},
                    {entry.ModelName}, {entry.TotalTokens}, {entry.DurationMilliseconds})
            """, cancellationToken);
    }
}
