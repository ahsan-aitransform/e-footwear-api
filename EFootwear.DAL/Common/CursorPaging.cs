using EFootwear.BLL.Common;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Common;

/// <summary>
/// Reads one page of a list with cursor paging. The query may be a LINQ query or plain SQL (<c>SqlQuery</c> / <c>SqlQueryRaw</c>) written without
/// ORDER BY, LIMIT and OFFSET: the order, the start of the page and its size are added around it here.
/// </summary>
internal static class CursorPaging
{
    public static async Task<PagedResult<TItem>> ToCursorPageAsync<TRow, TItem>(
        this IQueryable<TRow> source, CursorOrder<TRow> order, PageRequest pageRequest, long totalItemCount, Func<TRow, TItem> toItem,
        CancellationToken cancellationToken)
    {
        var rows = await order.Apply(source, pageRequest).ToListAsync(cancellationToken);
        return order.ToPage(rows, pageRequest, totalItemCount, toItem);
    }

    /// <summary>For a query that counts all its rows itself (<c>count(*) over()</c>) and hands the number back on every row.</summary>
    public static async Task<PagedResult<TItem>> ToCursorPageAsync<TRow, TItem>(
        this IQueryable<TRow> source, CursorOrder<TRow> order, PageRequest pageRequest, Func<TRow, long> totalItemCountOf, Func<TRow, TItem> toItem,
        CancellationToken cancellationToken)
    {
        var rows = await order.Apply(source, pageRequest).ToListAsync(cancellationToken);
        return order.ToPage(rows, pageRequest, rows.Count == 0 ? 0 : totalItemCountOf(rows[0]), toItem);
    }
}
