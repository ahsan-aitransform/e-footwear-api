namespace EFootwear.BLL.Inventory.Contracts;

/// <summary>One change of a store's bag count; <paramref name="Quantity"/> is signed (negative took bags out).</summary>
public sealed record ShoppingBagMovementResponse(
    Guid Id,
    Guid StoreId,
    string StoreName,
    string MovementTypeCode,
    int Quantity,
    int BalanceAfter,
    long? InvoiceNumber,
    string? Note,
    string? CreatedByName,
    DateTimeOffset CreatedAt);
