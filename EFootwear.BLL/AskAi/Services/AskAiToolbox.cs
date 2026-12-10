using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using EFootwear.BLL.AskAi.Abstractions;
using EFootwear.BLL.AskAi.Contracts;
using EFootwear.BLL.AskAi.LanguageModel;
using EFootwear.Domain.AskAi;

namespace EFootwear.BLL.AskAi.Services;

/// <summary>
/// The tools the language model may call while answering: describe_table and run_sql. The list of views and columns is not a tool: it goes into
/// the model's instructions up front (<see cref="IAskAiDataReader.GetSchemaOverviewAsync"/>), which saves a round trip per table on providers that
/// limit tokens per minute. A tool never throws: a problem goes back to the model as "Error: ..." so it can correct itself.
/// </summary>
internal sealed partial class AskAiToolbox(IAskAiDataReader dataReader, string timeZone)
{
    public const string DescribeTableToolName = "describe_table";
    public const string RunSqlToolName = "run_sql";

    public static readonly IReadOnlyList<LanguageModelToolDefinition> Definitions =
    [
        new(DescribeTableToolName,
            "Details of one table: what each column means, links to other tables and 3 sample rows. Use it when the column list in your " +
            "instructions is not enough, for example to see the allowed status values.",
            """{"type":"object","properties":{"table":{"type":"string","description":"Table name from your instructions, e.g. sale_lines"}},"required":["table"],"additionalProperties":false}"""),
        new(RunSqlToolName,
            $"Run ONE read-only PostgreSQL SELECT on the tables in your instructions and get the rows (up to {AskAiRules.MaximumRowsReturned}; you see the " +
            $"first {AskAiRules.RowsShownToModel}). Aggregate in SQL (sum, count, group by) instead of fetching many rows. If it fails you get the " +
            "database error: fix the query and try again.",
            """{"type":"object","properties":{"sql":{"type":"string","description":"A single SELECT or WITH ... SELECT query."}},"required":["sql"],"additionalProperties":false}"""),
    ];

    private static readonly JsonSerializerOptions ModelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public sealed record Outcome(string ResultForModel, AskAiStepResponse Step);

    public async Task<Outcome> RunAsync(LanguageModelToolCall call, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        JsonElement arguments;
        try
        {
            arguments = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson).RootElement;
            if (arguments.ValueKind != JsonValueKind.Object) throw new JsonException();
        }
        catch (JsonException)
        {
            return Failed(call.Name, null, null, "The arguments were not valid JSON.", stopwatch);
        }

        return call.Name switch
        {
            DescribeTableToolName => await DescribeTableAsync(ReadString(arguments, "table"), stopwatch, cancellationToken),
            RunSqlToolName => await RunSqlAsync(ReadString(arguments, "sql"), stopwatch, cancellationToken),
            _ => Failed(call.Name, null, null, $"There is no tool \"{call.Name}\". Use {DescribeTableToolName} or {RunSqlToolName}.", stopwatch),
        };
    }

    private async Task<Outcome> DescribeTableAsync(string requestedTableName, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var tableName = requestedTableName.Trim().ToLowerInvariant();
        if (tableName.StartsWith("ask_ai.", StringComparison.Ordinal)) tableName = tableName["ask_ai.".Length..];
        if (!TableName().IsMatch(tableName))
            return Failed(DescribeTableToolName, tableName, null, "Give a table name from your instructions.", stopwatch);
        try
        {
            var description = await dataReader.DescribeTableAsync(tableName, timeZone, cancellationToken);
            var result = ForModel(new
            {
                table = description.TableName,
                about = description.About,
                columns = description.Columns.Select(column => column.About is null
                    ? (object)new { column = column.Name, type = column.Type }
                    : new { column = column.Name, type = column.Type, about = column.About }),
                sample_rows = ToObjects(description.SampleRows),
            });
            return new Outcome(result, new AskAiStepResponse(DescribeTableToolName, tableName, null, true, null, stopwatch.ElapsedMilliseconds, null, null));
        }
        catch (AskAiQueryException exception)
        {
            return Failed(DescribeTableToolName, tableName, null, exception.Message, stopwatch);
        }
    }

    private async Task<Outcome> RunSqlAsync(string sql, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var check = AskAiSqlGuard.Check(sql);
        if (check is not { IsAllowed: true, SqlToRun: { } sqlToRun })
            return Failed(RunSqlToolName, null, sql, check.RefusalReason ?? "The query was refused.", stopwatch);
        try
        {
            var rows = await dataReader.RunQueryAsync(sqlToRun, timeZone, cancellationToken);
            var isCut = rows.Rows.Count > AskAiRules.MaximumRowsReturned;
            var kept = rows.Rows.Take(AskAiRules.MaximumRowsReturned).Select(row => row.Select(Cell).ToList()).ToList();
            var result = ForModel(new
            {
                columns = rows.Columns,
                rows = kept.Take(AskAiRules.RowsShownToModel),
                row_count = isCut ? (object)$"more than {AskAiRules.MaximumRowsReturned}" : kept.Count,
                note = kept.Count > AskAiRules.RowsShownToModel
                    ? $"Only the first {AskAiRules.RowsShownToModel} rows are shown: aggregate or add LIMIT."
                    : null,
            });
            var preview = new AskAiResultPreview(rows.Columns,
                kept.Take(AskAiRules.RowsShownInAnswer)
                    .Select(row => (IReadOnlyList<object?>)row.Select(value => value is string text ? PersonalDataMasker.Mask(text) : value).ToList())
                    .ToList());
            return new Outcome(result, new AskAiStepResponse(RunSqlToolName, null, sql, true, kept.Count, stopwatch.ElapsedMilliseconds, null, preview));
        }
        catch (AskAiQueryException exception)
        {
            return Failed(RunSqlToolName, null, sql, exception.Message, stopwatch);
        }
    }

    private static Outcome Failed(string tool, string? tableName, string? sql, string message, Stopwatch stopwatch)
    {
        var masked = PersonalDataMasker.Mask(message);
        if (masked.Length > 500) masked = masked[..500];
        return new Outcome($"Error: {masked}",
            new AskAiStepResponse(tool, tableName, sql, false, null, stopwatch.ElapsedMilliseconds, masked, null));
    }

    private static string ReadString(JsonElement arguments, string propertyName) =>
        arguments.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static object? Cell(object? value) =>
        value is string text && text.Length > AskAiRules.MaximumCellLength ? text[..AskAiRules.MaximumCellLength] + "…" : value;

    private static IEnumerable<Dictionary<string, object?>> ToObjects(AskAiQueryResult result) =>
        result.Rows.Select(row => result.Columns.Select((column, index) => (column, value: Cell(row[index])))
            .ToDictionary(pair => pair.column, pair => pair.value));

    /// <summary>The text the model gets: JSON, contact data masked, cut at the size limit.</summary>
    private static string ForModel(object value)
    {
        var text = PersonalDataMasker.Mask(JsonSerializer.Serialize(value, ModelJson));
        return text.Length > AskAiRules.MaximumToolResultLength ? text[..AskAiRules.MaximumToolResultLength] + "… (cut)" : text;
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex TableName();
}
