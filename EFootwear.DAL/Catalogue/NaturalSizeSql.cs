using System.Linq.Expressions;
using EFootwear.BLL.Common;

namespace EFootwear.DAL.Catalogue;

/// <summary>
/// Sizes in the order people expect: numbers by their value (7, 8, 9, 10), then the others (L, M, S) by their text. A list selects
/// <see cref="NumberColumn"/> from the size <c>v</c> and orders with <see cref="ThenByNaturalSize{TRow}"/>.
/// </summary>
internal static class NaturalSizeSql
{
    public const string NumberColumn = "case when v.size_code ~ '^[0-9]+(\\.[0-9]+)?$' then v.size_code::numeric end as \"SizeNumber\"";

    public static CursorOrder<TRow> ThenByNaturalSize<TRow>(
        this CursorOrder<TRow> order, Expression<Func<TRow, decimal?>> sizeNumber, Expression<Func<TRow, string>> sizeCode) =>
        order.Ascending(sizeNumber).Ascending(sizeCode);
}
