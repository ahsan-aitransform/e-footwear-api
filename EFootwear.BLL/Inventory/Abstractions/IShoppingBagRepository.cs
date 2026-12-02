using EFootwear.BLL.Inventory.Contracts;

namespace EFootwear.BLL.Inventory.Abstractions;

public interface IShoppingBagRepository
{
    /// <summary>Every active store except the head office, with its bags (zero when none were ever added).</summary>
    Task<IReadOnlyList<ShoppingBagStockResponse>> ListStockAsync(CancellationToken cancellationToken);

    Task<int> GetQuantityOnHandAsync(Guid storeId, CancellationToken cancellationToken);

    /// <summary>One row per store and day with a change in the dates, newest day first.</summary>
    Task<IReadOnlyList<ShoppingBagDayResponse>> ListDaysAsync(Guid? storeId, DateOnly fromDate, DateOnly toDate, CancellationToken cancellationToken);

    /// <summary>Changes the count by the signed quantity and answers the bags left. Refused when the store would go below zero.</summary>
    Task<int> PostMoveAsync(Guid storeId, string movementTypeCode, int signedQuantity, Guid? invoiceId, string? note, Guid? clientTransactionId,
        CancellationToken cancellationToken);
}
