namespace EFootwear.BLL.Common;

/// <summary>
/// What a list endpoint receives from the grid: where the page starts, how many rows, how to sort and what to search for.
/// Bind it from the query string: <c>?cursor=...&amp;pageSize=50&amp;sortField=name&amp;sortDirection=Descending&amp;searchText=bata</c>.
/// The first page has no cursor; every further page is asked for with the <c>nextCursor</c> of the page before it, with the same
/// filters and the same order. Use <see cref="Normalized"/> before querying so a client can never ask for a negative or huge page.
/// </summary>
public sealed record PageRequest(
    string? Cursor = null,
    int PageSize = PaginationDefaults.DefaultPageSize,
    string? SortField = null,
    SortDirection SortDirection = SortDirection.Ascending,
    string? SearchText = null)
{
    /// <summary>The same request with the page size forced into its allowed range and empty texts removed.</summary>
    public PageRequest Normalized() => this with
    {
        Cursor = string.IsNullOrWhiteSpace(Cursor) ? null : Cursor.Trim(),
        PageSize = Math.Clamp(PageSize, 1, PaginationDefaults.MaximumPageSize),
        SearchText = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
    };
}
