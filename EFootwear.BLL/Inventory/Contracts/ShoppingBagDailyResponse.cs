namespace EFootwear.BLL.Inventory.Contracts;

/// <summary>
/// One store on one day (the company's clock): the bags it held when the day began, what was added, what sales used (bags of voided sales given back),
/// what was removed, and what was left when the day ended. Opening + Added - UsedInSales - Removed = Remaining. <paramref name="RemovalReasons"/> are the
/// notes of the day's removals.
/// </summary>
public sealed record ShoppingBagDayResponse(
    Guid StoreId,
    string StoreName,
    DateOnly Date,
    int Opening,
    int Added,
    int UsedInSales,
    int Removed,
    int Remaining,
    string? RemovalReasons);

/// <summary>The days asked for, newest first, with the totals of the columns that add up.</summary>
public sealed record ShoppingBagDailyResponse(IReadOnlyList<ShoppingBagDayResponse> Rows, int TotalAdded, int TotalUsedInSales, int TotalRemoved);
