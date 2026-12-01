using System.Text.Json.Serialization;

namespace EFootwear.BLL.Common;

/// <summary>
/// One page of a list plus what a grid needs to draw its pager. JSON (the frontend contract,
/// lib/types/pagination.ts): <c>{ items, pageSize, totalCount, nextCursor }</c>. <c>nextCursor</c> is null on the last page.
/// </summary>
public sealed record PagedResult<TItem>(
    IReadOnlyList<TItem> Items,
    int PageSize,
    [property: JsonPropertyName("totalCount")] long TotalItemCount,
    string? NextCursor)
{
    public static PagedResult<TItem> Empty(PageRequest pageRequest) => new([], pageRequest.PageSize, 0, null);

    /// <summary>The same page showing other items, one for each item of this page.</summary>
    public PagedResult<TOther> WithItems<TOther>(IReadOnlyList<TOther> items) => new(items, PageSize, TotalItemCount, NextCursor);
}
