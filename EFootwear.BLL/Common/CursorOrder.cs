using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EFootwear.Domain.Common;

namespace EFootwear.BLL.Common;

/// <summary>
/// The order of one list and the cursor paging that follows from it (works with EF Core without referencing it). A page starts after the last row of
/// the page before it: the cursor carries the sort values of that row, so rows added or removed meanwhile never make the next page repeat or skip
/// rows, as skipping a number of rows would.
///
///   var order = new CursorOrder&lt;InvoiceRow&gt;().Descending(row => row.SaleDate).Descending(row => row.InvoiceNumber).Ascending(row => row.Id);
///
/// The last key must be unique (for example the id). A key that can be null sorts as PostgreSQL sorts it: after every value when ascending, before
/// every value when descending.
/// </summary>
public sealed class CursorOrder<TRow>
{
    private const string InvalidCursorMessage = "This page position is no longer valid. Start the list again from the first page.";

    private readonly List<ICursorKey> keys = [];

    public CursorOrder<TRow> Ascending<TKey>(Expression<Func<TRow, TKey>> keySelector) => Then(keySelector, SortDirection.Ascending);

    public CursorOrder<TRow> Descending<TKey>(Expression<Func<TRow, TKey>> keySelector) => Then(keySelector, SortDirection.Descending);

    public CursorOrder<TRow> Then<TKey>(Expression<Func<TRow, TKey>> keySelector, SortDirection direction)
    {
        keys.Add(new CursorKey<TKey>(keySelector, direction));
        return this;
    }

    /// <summary>
    /// The rows of the requested page in this order, and one row more, which only tells whether another page follows. Give the fetched rows to
    /// <see cref="ToPage{TItem}"/>.
    /// </summary>
    public IQueryable<TRow> Apply(IQueryable<TRow> source, PageRequest pageRequest)
    {
        if (keys.Count == 0) throw new InvalidOperationException("A list needs at least one sort key.");
        pageRequest = pageRequest.Normalized();
        if (pageRequest.Cursor is { } cursor) source = source.Where(StartsAfter(cursor));

        var ordered = keys[0].OrderFirst(source);
        foreach (var key in keys.Skip(1)) ordered = key.OrderNext(ordered);
        return ordered.Take(pageRequest.PageSize + 1);
    }

    /// <summary>The page made of the rows that <see cref="Apply"/> fetched, with the cursor of the page after it when there is one.</summary>
    public PagedResult<TItem> ToPage<TItem>(IReadOnlyList<TRow> fetchedRows, PageRequest pageRequest, long totalItemCount, Func<TRow, TItem> toItem)
    {
        pageRequest = pageRequest.Normalized();
        var hasNextPage = fetchedRows.Count > pageRequest.PageSize;
        var pageRows = hasNextPage ? fetchedRows.Take(pageRequest.PageSize).ToList() : fetchedRows;
        return new PagedResult<TItem>(pageRows.Select(toItem).ToList(), pageRequest.PageSize, totalItemCount,
                                      hasNextPage ? CursorAfter(pageRows[^1]) : null);
    }

    // ------------------------------------------------------------------ the cursor

    private sealed record CursorContent(string Order, JsonElement[] Values);

    // Changes when the sort field or direction changes, so a cursor of one order is never read as a cursor of another.
    private string OrderSignature() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', keys.Select(key => key.Description)))), 0, 8);

    private string CursorAfter(TRow row)
    {
        var content = new CursorContent(OrderSignature(), keys.Select(key => key.ReadValue(row)).ToArray());
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(content)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private Expression<Func<TRow, bool>> StartsAfter(string cursor)
    {
        var values = ReadCursor(cursor);
        var row = Expression.Parameter(typeof(TRow), "row");

        // (first key is after) or (first equal and second is after) or (first and second equal and third is after) ...
        Expression? isAfter = null;
        Expression? previousKeysEqual = null;
        for (var index = 0; index < keys.Count; index++)
        {
            if (keys[index].IsAfter(row, values[index]) is { } thisKeyAfter)
            {
                var branch = previousKeysEqual is null ? thisKeyAfter : Expression.AndAlso(previousKeysEqual, thisKeyAfter);
                isAfter = isAfter is null ? branch : Expression.OrElse(isAfter, branch);
            }
            var equal = keys[index].IsEqual(row, values[index]);
            previousKeysEqual = previousKeysEqual is null ? equal : Expression.AndAlso(previousKeysEqual, equal);
        }

        var condition = isAfter ?? Expression.Constant(false);
        // Says nothing new, but lets the database walk an index of the first key instead of reading every earlier row.
        if (keys[0].IsNotBefore(row, values[0]) is { } firstKeyBound) condition = Expression.AndAlso(firstKeyBound, condition);
        return Expression.Lambda<Func<TRow, bool>>(condition, row);
    }

    private object?[] ReadCursor(string cursor)
    {
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
            var content = JsonSerializer.Deserialize<CursorContent>(bytes);
            if (content?.Values is null || content.Order != OrderSignature() || content.Values.Length != keys.Count)
                throw new DomainException(ErrorKind.Validation, InvalidCursorMessage);
            return keys.Select((key, index) => key.ParseValue(content.Values[index])).ToArray();
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw new DomainException(ErrorKind.Validation, InvalidCursorMessage);
        }
    }

    // ------------------------------------------------------------------ one sort key

    private interface ICursorKey
    {
        string Description { get; }
        IOrderedQueryable<TRow> OrderFirst(IQueryable<TRow> source);
        IOrderedQueryable<TRow> OrderNext(IOrderedQueryable<TRow> source);
        JsonElement ReadValue(TRow row);
        object? ParseValue(JsonElement value);
        Expression IsEqual(ParameterExpression row, object? value);

        /// <summary>The rows that come after the value in this key. Null when no row can.</summary>
        Expression? IsAfter(ParameterExpression row, object? value);

        /// <summary>The rows that are equal to the value or come after it. Null when that does not narrow anything worth saying.</summary>
        Expression? IsNotBefore(ParameterExpression row, object? value);
    }

    private sealed class CursorKey<TKey>(Expression<Func<TRow, TKey>> keySelector, SortDirection direction) : ICursorKey
    {
        private static readonly bool CanBeNull = default(TKey) is null;

        private readonly Lazy<Func<TRow, TKey>> readKey = new(keySelector.Compile);

        public string Description => $"{keySelector.Body}:{direction}";

        private bool IsDescending => direction == SortDirection.Descending;

        public IOrderedQueryable<TRow> OrderFirst(IQueryable<TRow> source) =>
            IsDescending ? source.OrderByDescending(keySelector) : source.OrderBy(keySelector);

        public IOrderedQueryable<TRow> OrderNext(IOrderedQueryable<TRow> source) =>
            IsDescending ? source.ThenByDescending(keySelector) : source.ThenBy(keySelector);

        public JsonElement ReadValue(TRow row) => JsonSerializer.SerializeToElement(readKey.Value(row));

        public object? ParseValue(JsonElement value)
        {
            var parsed = value.Deserialize<TKey>();
            if (parsed is null && !CanBeNull) throw new DomainException(ErrorKind.Validation, InvalidCursorMessage);
            return parsed;
        }

        public Expression IsEqual(ParameterExpression row, object? value) =>
            value is null ? Expression.Equal(KeyOf(row), Null()) : Expression.Equal(KeyOf(row), Parameter(value));

        public Expression? IsAfter(ParameterExpression row, object? value)
        {
            // Null is the largest value: nothing follows it ascending, every value follows it descending.
            if (value is null) return IsDescending ? Expression.NotEqual(KeyOf(row), Null()) : null;
            if (value is bool flag) return flag == IsDescending ? Expression.Equal(KeyOf(row), Expression.Constant((TKey)(object)!flag, typeof(TKey))) : null;

            var after = Compare(KeyOf(row), Parameter(value), IsDescending ? ExpressionType.LessThan : ExpressionType.GreaterThan);
            return CanBeNull && !IsDescending ? Expression.OrElse(after, Expression.Equal(KeyOf(row), Null())) : after;
        }

        public Expression? IsNotBefore(ParameterExpression row, object? value)
        {
            if (value is bool) return null;
            if (value is null) return IsDescending ? null : Expression.Equal(KeyOf(row), Null());

            var notBefore = Compare(KeyOf(row), Parameter(value), IsDescending ? ExpressionType.LessThanOrEqual : ExpressionType.GreaterThanOrEqual);
            return CanBeNull && !IsDescending ? Expression.OrElse(notBefore, Expression.Equal(KeyOf(row), Null())) : notBefore;
        }

        private Expression KeyOf(ParameterExpression row) => new ParameterReplacer(keySelector.Parameters[0], row).Visit(keySelector.Body);

        private static Expression Null() => Expression.Constant(null, typeof(TKey));

        // Read through a property, as a captured variable is, so that the value reaches the database as a parameter and not as SQL text.
        private static Expression Parameter(object value) =>
            Expression.Property(Expression.Constant(new CursorValue<TKey>((TKey)value)), nameof(CursorValue<TKey>.Value));

        private static Expression Compare(Expression key, Expression value, ExpressionType comparison)
        {
            if (typeof(TKey) != typeof(string)) return Expression.MakeBinary(comparison, key, value);

            var compare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;
            return Expression.MakeBinary(comparison, Expression.Call(compare, key, value), Expression.Constant(0));
        }
    }

    private sealed class CursorValue<TKey>(TKey value)
    {
        public TKey Value { get; } = value;
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
