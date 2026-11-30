namespace EFootwear.Domain.Inventory;

/// <summary>Why the bag count of a store changed (inv.shopping_bag_movements.movement_type).</summary>
public static class ShoppingBagMovementTypeCodes
{
    public const string Added = "ADDED";
    public const string Removed = "REMOVED";
    public const string Sale = "SALE";
    public const string SaleVoid = "SALE_VOID";
}
