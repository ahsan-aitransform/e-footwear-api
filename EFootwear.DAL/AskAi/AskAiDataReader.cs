using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.Contracts;
using EFootwear.BLL.Common;
using EFootwear.DAL.Persistence;
using EFootwear.Domain.AskAi;
using Npgsql;

namespace EFootwear.DAL.AskAi;

/// <summary>
/// Reads the ask_ai views (migration 1532) as the read-only Ask AI login. Every call:
///  1. opens a READ ONLY transaction (the login is read-only by default too) that is always rolled back;
///  2. sets the same session scope as <see cref="DatabaseSession"/> (company, user, stores of the person asking), so row-level security and the
///     views' own filters show only that company and those stores, plus a 5 second statement timeout, search_path = ask_ai and the company's time zone;
///  3. runs the query. A database error is returned as <see cref="AskAiQueryException"/> with PostgreSQL's message, for the model to correct.
/// Before the first query it checks that the login is not a superuser, does not bypass row-level security and is not the application role.
/// </summary>
public sealed partial class AskAiDataReader(AskAiReaderDataSource readerDataSource, RequestContext requestContext) : IAskAiDataReader
{
    private const string SchemaName = "ask_ai";
    private const string QueryCancelledSqlState = "57014";
    private static readonly TimeSpan SchemaOverviewCacheDuration = TimeSpan.FromMinutes(5);

    private static readonly Lock CacheLock = new();
    private static (DateTimeOffset LoadedAt, string Text)? _schemaOverview;
    private static volatile bool _loginVerified;

    private const string ApplyScopeSql = $"""
        select set_config('{SessionContextKeys.CompanyId}',             $1, true),
               set_config('{SessionContextKeys.UserId}',                $2, true),
               set_config('{SessionContextKeys.AllStores}',             $3, true),
               set_config('{SessionContextKeys.StoreIds}',              $4, true),
               set_config('{SessionContextKeys.PlatformAdministrator}', '{SessionContextKeys.Off}', true),
               set_config('statement_timeout', $5, true),
               set_config('search_path', '{SchemaName}', true),
               set_config('TimeZone', $6, true)
        """;

    public bool IsConfigured => readerDataSource.DataSource is not null;

    public async Task<string> GetSchemaOverviewAsync(CancellationToken cancellationToken)
    {
        lock (CacheLock)
        {
            if (_schemaOverview is { } cached && DateTimeOffset.UtcNow - cached.LoadedAt < SchemaOverviewCacheDuration) return cached.Text;
        }

        var text = await InReadOnlyScopeAsync(TimeZoneInfo.Utc.Id, async (connection, transaction) =>
        {
            var overview = new StringBuilder();
            await using (var rulesCommand = new NpgsqlCommand(
                             $"select coalesce(obj_description(oid, 'pg_namespace'), '') from pg_namespace where nspname = '{SchemaName}'",
                             connection, transaction))
                overview.Append("Business rules: ").Append(await rulesCommand.ExecuteScalarAsync(cancellationToken)).Append("\n\nTables:\n");

            await using var command = new NpgsqlCommand($"""
                select c.relname, coalesce(obj_description(c.oid, 'pg_class'), ''),
                       string_agg(a.attname || ' ' || format_type(a.atttypid, a.atttypmod), ', ' order by a.attnum)
                  from pg_class c
                  join pg_namespace n on n.oid = c.relnamespace
                  join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                 where n.nspname = '{SchemaName}' and c.relkind in ('v', 'r', 'm') and has_table_privilege(c.oid, 'select')
                 group by c.oid, c.relname
                 order by c.relname
                """, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var about = reader.GetString(1);
                overview.Append("- ").Append(reader.GetString(0)).Append(about.Length > 0 ? $" ({about})" : "")
                        .Append(": ").Append(ShortTypeNames(reader.GetString(2))).Append('\n');
            }
            return overview.ToString();
        }, cancellationToken);

        lock (CacheLock) _schemaOverview = (DateTimeOffset.UtcNow, text);
        return text;
    }

    public Task<AskAiTableDescription> DescribeTableAsync(string tableName, string timeZone, CancellationToken cancellationToken)
    {
        if (!ViewName().IsMatch(tableName))
            throw new AskAiQueryException("Give a table name from your instructions.");
        return InReadOnlyScopeAsync(timeZone, async (connection, transaction) =>
        {
            string? about = null;
            var columns = new List<AskAiColumnDescription>();
            await using (var command = new NpgsqlCommand($"""
                             select obj_description(c.oid, 'pg_class'), a.attname, format_type(a.atttypid, a.atttypmod), col_description(c.oid, a.attnum)
                               from pg_class c
                               join pg_namespace n on n.oid = c.relnamespace
                               join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                              where n.nspname = '{SchemaName}' and c.relname = $1 and has_table_privilege(c.oid, 'select')
                              order by a.attnum
                             """, connection, transaction) { Parameters = { new() { Value = tableName } } })
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    about ??= reader.IsDBNull(0) ? null : reader.GetString(0);
                    columns.Add(new AskAiColumnDescription(reader.GetString(1), ShortTypeNames(reader.GetString(2)),
                        reader.IsDBNull(3) ? null : reader.GetString(3)));
                }
            }
            if (columns.Count == 0)
                throw new AskAiQueryException($"There is no table \"{tableName}\". Use one of the tables listed in your instructions.");

            var sampleRows = await ReadRowsAsync(
                new NpgsqlCommand($"select * from {SchemaName}.\"{tableName}\" limit 3", connection, transaction), timeZone, cancellationToken);
            return new AskAiTableDescription(tableName, about, columns, sampleRows);
        }, cancellationToken);
    }

    public Task<AskAiQueryResult> RunQueryAsync(string checkedSql, string timeZone, CancellationToken cancellationToken) =>
        InReadOnlyScopeAsync(timeZone, (connection, transaction) =>
            ReadRowsAsync(new NpgsqlCommand(checkedSql, connection, transaction), timeZone, cancellationToken), cancellationToken);

    private async Task<T> InReadOnlyScopeAsync<T>(
        string timeZone, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        var dataSource = readerDataSource.DataSource
            ?? throw new InvalidOperationException($"ConnectionStrings:{AskAiSettings.ReaderConnectionStringName} is not set.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        if (!_loginVerified) await VerifyLoginIsRestrictedAsync(connection, cancellationToken);

        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            await using (var readOnly = new NpgsqlCommand("set transaction read only", connection, transaction))
                await readOnly.ExecuteNonQueryAsync(cancellationToken);
            await using (var scope = new NpgsqlCommand(ApplyScopeSql, connection, transaction)
                         {
                             Parameters =
                             {
                                 new() { Value = requestContext.CompanyId.ToString() },
                                 new() { Value = requestContext.UserId.ToString() },
                                 new() { Value = requestContext.HasAccessToAllStores ? SessionContextKeys.On : SessionContextKeys.Off },
                                 new() { Value = string.Join(',', requestContext.AssignedStoreIds) },
                                 new() { Value = $"{AskAiRules.QueryTimeoutSeconds}s" },
                                 new() { Value = timeZone },
                             },
                         })
                await scope.ExecuteNonQueryAsync(cancellationToken);

            return await work(connection, transaction);
        }
        catch (PostgresException exception) when (exception.SqlState == QueryCancelledSqlState && !cancellationToken.IsCancellationRequested)
        {
            throw new AskAiQueryException(
                $"The query took longer than {AskAiRules.QueryTimeoutSeconds} seconds. Make it simpler or filter by date.", exception);
        }
        catch (PostgresException exception)
        {
            var message = exception.MessageText + (string.IsNullOrEmpty(exception.Hint) ? "" : $" Hint: {exception.Hint}");
            throw new AskAiQueryException(message, exception);
        }
        finally
        {
            // never committed: whatever ran is always thrown away
            if (connection.State == ConnectionState.Open)
            {
                try { await transaction.RollbackAsync(CancellationToken.None); } catch (NpgsqlException) { /* connection already broken */ }
            }
        }
    }

    /// <summary>Refuses to run the model's SQL as a login that could see past row-level security or write.</summary>
    private static async Task VerifyLoginIsRestrictedAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select r.rolsuper or r.rolbypassrls
                   or exists (select 1 from pg_roles application_role
                               where application_role.rolname = 'pos_app' and pg_has_role(current_user, application_role.oid, 'MEMBER'))
              from pg_roles r
             where r.rolname = current_user
            """, connection);
        if (await command.ExecuteScalarAsync(cancellationToken) is not false)
            throw new InvalidOperationException(
                $"ConnectionStrings:{AskAiSettings.ReaderConnectionStringName} must be the read-only Ask AI login (db/create_ai_login.sql): " +
                "not a superuser, without BYPASSRLS and not a member of pos_app.");
        _loginVerified = true;
    }

    private static async Task<AskAiQueryResult> ReadRowsAsync(NpgsqlCommand command, string timeZone, CancellationToken cancellationToken)
    {
        await using var _ = command;
        command.CommandTimeout = AskAiRules.QueryTimeoutSeconds + 5;
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<IReadOnlyList<object?>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new object?[reader.FieldCount];
            for (var index = 0; index < reader.FieldCount; index++) row[index] = ReadCell(reader, index, zone);
            rows.Add(row);
        }
        return new AskAiQueryResult(columns, rows);
    }

    /// <summary>A cell as JSON-friendly value; dates and times become text in the company's time zone.</summary>
    private static object? ReadCell(NpgsqlDataReader reader, int index, TimeZoneInfo zone)
    {
        if (reader.IsDBNull(index)) return null;
        return reader.GetDataTypeName(index) switch
        {
            "timestamp with time zone" => TimeZoneInfo.ConvertTimeFromUtc(reader.GetFieldValue<DateTime>(index), zone)
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            "timestamp without time zone" => reader.GetFieldValue<DateTime>(index).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            "date" => reader.GetFieldValue<DateOnly>(index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "uuid" => reader.GetGuid(index).ToString(),
            "boolean" => reader.GetBoolean(index),
            "smallint" or "integer" or "bigint" => Convert.ToInt64(reader.GetValue(index), CultureInfo.InvariantCulture),
            "numeric" => reader.GetDecimal(index),
            "real" or "double precision" => reader.GetDouble(index),
            _ => reader.GetValue(index) switch
            {
                string text => text,
                Array array => string.Join(", ", array.Cast<object?>()),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                var other => other.ToString(),
            },
        };
    }

    private static string ShortTypeNames(string text) =>
        text.Replace("timestamp with time zone", "timestamptz", StringComparison.Ordinal)
            .Replace("character varying", "text", StringComparison.Ordinal);

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex ViewName();
}
