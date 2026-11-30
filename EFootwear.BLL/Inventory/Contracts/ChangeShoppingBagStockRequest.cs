namespace EFootwear.BLL.Inventory.Contracts;

/// <summary>
/// Bags put into or taken out of a store's stock. <paramref name="Quantity"/> is always positive; the endpoint says which way it goes.
/// <paramref name="ClientTransactionId"/> is sent again unchanged on a retry, so the count changes once. A removal needs a <paramref name="Note"/>.
/// </summary>
public sealed record ChangeShoppingBagStockRequest(Guid StoreId, int Quantity, string? Note, Guid ClientTransactionId);
