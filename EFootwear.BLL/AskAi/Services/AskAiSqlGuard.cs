using System.Text;
using System.Text.RegularExpressions;
using EFootwear.Domain.AskAi;

namespace EFootwear.BLL.AskAi.Services;

/// <summary>
/// Checks SQL written by the language model before it runs. This is the first of several walls, not the only one: the query also runs in a
/// read-only transaction, as a login that can read nothing but the ask_ai views, under the company and store row-level security of the person
/// asking, with a 5 second timeout. The guard keeps the obvious out and gives the model a clear reason it can fix:
/// one SELECT (or WITH ... SELECT), no writing words, no system catalogs or settings, and only functions from an allow-list (so nothing like
/// set_config can change whose data is visible).
/// </summary>
public static partial class AskAiSqlGuard
{
    private static readonly HashSet<string> AllowedBeforeParenthesis = new(StringComparer.Ordinal)
    {
        // SQL words that may stand before "("
        "select", "from", "where", "and", "or", "not", "in", "exists", "any", "all", "some", "as", "on", "using", "join", "values", "over",
        "filter", "within", "group", "by", "partition", "when", "then", "else", "case", "between", "like", "ilike", "is", "distinct", "lateral",
        "union", "intersect", "except", "having", "order", "limit", "offset", "end", "with", "row", "array", "cast", "returning",
        // type names in casts like numeric(12,2)
        "numeric", "decimal", "varchar", "char", "character", "timestamp", "timestamptz", "time", "interval",
        // aggregates and window functions
        "count", "sum", "avg", "min", "max", "string_agg", "array_agg", "bool_and", "bool_or", "every", "stddev", "stddev_pop", "stddev_samp",
        "variance", "var_pop", "var_samp", "percentile_cont", "percentile_disc", "mode", "corr", "row_number", "rank", "dense_rank",
        "percent_rank", "cume_dist", "ntile", "lag", "lead", "first_value", "last_value", "nth_value",
        // numbers
        "round", "floor", "ceil", "ceiling", "trunc", "abs", "sign", "mod", "power", "sqrt", "div", "greatest", "least", "coalesce", "nullif",
        // dates
        "now", "date", "age", "extract", "date_part", "date_trunc", "make_date", "make_interval", "justify_days", "justify_interval",
        "to_char", "to_date", "to_timestamp", "to_number", "generate_series",
        // text and arrays
        "lower", "upper", "initcap", "trim", "btrim", "ltrim", "rtrim", "length", "char_length", "substring", "substr", "left", "right",
        "position", "strpos", "replace", "concat", "concat_ws", "split_part", "lpad", "rpad", "unnest", "cardinality", "array_length",
        "array_to_string",
    };

    public static AskAiSqlCheckResult Check(string? sql)
    {
        var query = (sql ?? "").Trim().TrimEnd(';', ' ', '\t', '\r', '\n').Trim();
        if (query.Length == 0) return AskAiSqlCheckResult.Refused("The query is empty.");
        if (query.Length > AskAiRules.MaximumSqlLength)
            return AskAiSqlCheckResult.Refused($"The query is longer than {AskAiRules.MaximumSqlLength} characters. Write a shorter one.");

        var scannable = ToScannableText(query);
        if (scannable.Contains(';'))
            return AskAiSqlCheckResult.Refused("Send one statement only (no ';').");
        if (!StartsWithSelectOrWith().IsMatch(scannable))
            return AskAiSqlCheckResult.Refused("Only a SELECT query (or WITH ... SELECT) is allowed.");
        if (WritingWord().Match(scannable) is { Success: true } writing)
            return AskAiSqlCheckResult.Refused($"\"{writing.Value.ToUpperInvariant()}\" is not allowed: you can only read data.");
        if (BlockedName().Match(scannable) is { Success: true } blocked)
            return AskAiSqlCheckResult.Refused($"\"{blocked.Value}\" is not available. Use only the tables in your instructions.");
        if (QualifiedFunctionCall().IsMatch(scannable))
            return AskAiSqlCheckResult.Refused("Call functions without a schema name (for example sum(...), not x.sum(...)).");
        foreach (Match call in FunctionCall().Matches(scannable))
        {
            var name = call.Groups["name"].Value;
            if (!AllowedBeforeParenthesis.Contains(name))
                return AskAiSqlCheckResult.Refused(
                    $"The function {name}() is not allowed. Use common SQL functions such as sum, count, avg, round, coalesce, date_trunc, extract, to_char.");
        }

        return AskAiSqlCheckResult.Allowed($"select * from (\n{query}\n) as ask_ai_result limit {AskAiRules.MaximumRowsReturned + 1}");
    }

    /// <summary>
    /// The query in lower case with comments removed, string and dollar-quoted literals emptied and identifier quotes dropped, so the checks
    /// see only SQL words (a ';' or "delete" inside a text value is harmless, "pg_class" in quotes is not).
    /// </summary>
    internal static string ToScannableText(string sql)
    {
        var output = new StringBuilder(sql.Length);
        var index = 0;
        while (index < sql.Length)
        {
            var current = sql[index];
            var next = index + 1 < sql.Length ? sql[index + 1] : '\0';
            if (current == '-' && next == '-')
            {
                while (index < sql.Length && sql[index] != '\n') index++;
                output.Append(' ');
            }
            else if (current == '/' && next == '*')
            {
                var depth = 0;
                do
                {
                    if (sql[index] == '/' && index + 1 < sql.Length && sql[index + 1] == '*') { depth++; index += 2; }
                    else if (sql[index] == '*' && index + 1 < sql.Length && sql[index + 1] == '/') { depth--; index += 2; }
                    else index++;
                } while (index < sql.Length && depth > 0);
                output.Append(' ');
            }
            else if (current == '\'')
            {
                var allowsBackslashEscapes = index > 0 && (sql[index - 1] == 'e' || sql[index - 1] == 'E')
                                             && (index < 2 || !char.IsLetterOrDigit(sql[index - 2]) && sql[index - 2] != '_');
                index++;
                while (index < sql.Length)
                {
                    if (allowsBackslashEscapes && sql[index] == '\\') { index += 2; continue; }
                    if (sql[index] == '\'')
                    {
                        if (index + 1 < sql.Length && sql[index + 1] == '\'') { index += 2; continue; }
                        break;
                    }
                    index++;
                }
                index++;
                output.Append("''");
            }
            else if (current == '$' && DollarQuoteTag().Match(sql, index) is { Success: true } tag && tag.Index == index)
            {
                var end = sql.IndexOf(tag.Value, index + tag.Length, StringComparison.Ordinal);
                index = end < 0 ? sql.Length : end + tag.Length;
                output.Append("''");
            }
            else if (current == '"')
            {
                index++;
                while (index < sql.Length && sql[index] != '"') output.Append(char.ToLowerInvariant(sql[index++]));
                index++;
            }
            else
            {
                output.Append(char.ToLowerInvariant(current));
                index++;
            }
        }
        return output.ToString();
    }

    [GeneratedRegex(@"^\s*\(*\s*(select|with)\b")]
    private static partial Regex StartsWithSelectOrWith();

    [GeneratedRegex(@"\b(insert|update|delete|merge|upsert|drop|alter|create|grant|revoke|truncate|copy|call|execute|do|prepare|deallocate|listen|notify|unlisten|lock|vacuum|analyze|cluster|reindex|refresh|discard|reset|set|security|into|import|load|checkpoint)\b")]
    private static partial Regex WritingWord();

    [GeneratedRegex(@"\b(pg_\w+|information_schema|current_setting|set_config|dblink\w*|lo_\w+|\w+_to_xml\w*|query_to_\w+|txid_\w+|version|inet_\w+|current_user|session_user|current_role|current_schema\w*|current_database)\b")]
    private static partial Regex BlockedName();

    [GeneratedRegex(@"\.\s*[a-z_][a-z0-9_$]*\s*\(")]
    private static partial Regex QualifiedFunctionCall();

    [GeneratedRegex(@"\b(?<name>[a-z_][a-z0-9_$]*)\s*\(")]
    private static partial Regex FunctionCall();

    [GeneratedRegex(@"\$[A-Za-z_]*\$")]
    private static partial Regex DollarQuoteTag();
}
