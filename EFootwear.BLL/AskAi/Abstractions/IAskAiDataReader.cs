using EFootwear.BLL.AskAi.Contracts;

namespace EFootwear.BLL.AskAi.Abstractions;

/// <summary>
/// Reads the ask_ai views (migration 1532) through the read-only Ask AI login, limited to the company and stores of the person asking.
/// Every call is its own read-only transaction, rolled back at the end. Database errors come back as <see cref="AskAiQueryException"/>.
/// </summary>
public interface IAskAiDataReader
{
    /// <summary>False when no read-only login is configured (ConnectionStrings:AskAiReader).</summary>
    bool IsConfigured { get; }

    /// <summary>The business rules, the views and their columns, as text for the model's instructions.</summary>
    Task<string> GetSchemaOverviewAsync(CancellationToken cancellationToken);

    Task<AskAiTableDescription> DescribeTableAsync(string tableName, string timeZone, CancellationToken cancellationToken);

    /// <summary>Runs SQL that <c>AskAiSqlGuard</c> accepted. Times are shown in <paramref name="timeZone"/>.</summary>
    Task<AskAiQueryResult> RunQueryAsync(string checkedSql, string timeZone, CancellationToken cancellationToken);
}
