namespace EFootwear.BLL.Inventory.Contracts;

public sealed record ShoppingBagStockResponse(Guid StoreId, string StoreName, int QuantityOnHand);
