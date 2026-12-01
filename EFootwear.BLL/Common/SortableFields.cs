using System.Linq.Expressions;

namespace EFootwear.BLL.Common;

/// <summary>
/// The columns a list may be sorted by. A client names a field ("name", "createdAt"); this map turns the name into a
/// real expression, so a client can never sort by something that was not offered (and never injects a column name).
/// Build one per list in the repository; it makes the <see cref="CursorOrder{TRow}"/> of a request.
///
///   private static readonly SortableFields&lt;Product&gt; ProductSortableFields = new SortableFields&lt;Product&gt;()
///       .Allow("name", product => product.Name)
///       .Allow("createdAt", product => product.CreatedAt);
/// </summary>
public sealed class SortableFields<TEntity>
{
    private readonly Dictionary<string, Action<CursorOrder<TEntity>, SortDirection>> orderings = new(StringComparer.OrdinalIgnoreCase);

    public SortableFields<TEntity> Allow<TKey>(string fieldName, Expression<Func<TEntity, TKey>> keySelector)
    {
        orderings[fieldName] = (order, direction) => order.Then(keySelector, direction);
        return this;
    }

    /// <summary>A field whose empty values stay at the end in both directions. <paramref name="isEmptySelector"/> says which rows have none.</summary>
    public SortableFields<TEntity> AllowWithEmptyLast<TKey>(
        string fieldName, Expression<Func<TEntity, bool>> isEmptySelector, Expression<Func<TEntity, TKey>> keySelector)
    {
        orderings[fieldName] = (order, direction) => order.Ascending(isEmptySelector).Then(keySelector, direction);
        return this;
    }

    /// <summary>
    /// The order that begins with the requested field, or an order with no key yet when the field is not allowed. The caller adds the keys that break
    /// ties (or give the default order); the last of them must be unique.
    /// </summary>
    public CursorOrder<TEntity> Requested(PageRequest pageRequest, out bool isFieldAllowed)
    {
        var order = new CursorOrder<TEntity>();
        Action<CursorOrder<TEntity>, SortDirection>? ordering = null;
        isFieldAllowed = pageRequest.SortField is not null && orderings.TryGetValue(pageRequest.SortField, out ordering);
        ordering?.Invoke(order, pageRequest.SortDirection);
        return order;
    }

    /// <summary>The requested field, then <paramref name="uniqueKeySelector"/> ascending (which alone is the default order).</summary>
    public CursorOrder<TEntity> OrderFor<TUniqueKey>(PageRequest pageRequest, Expression<Func<TEntity, TUniqueKey>> uniqueKeySelector) =>
        Requested(pageRequest, out _).Ascending(uniqueKeySelector);
}
