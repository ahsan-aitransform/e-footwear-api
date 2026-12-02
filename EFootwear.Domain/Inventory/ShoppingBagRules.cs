using EFootwear.Domain.Common;

namespace EFootwear.Domain.Inventory;

/// <summary>
/// The free shopping bag handed out with a sale. It is not a product: one kind of bag, counted in whole pieces per store (migration 1508, whose
/// function stays the authority on the count). The two limits only catch typing mistakes.
/// </summary>
public static class ShoppingBagRules
{
    public const int MaximumBagsPerSale = 100;
    public const int MaximumBagsPerStockChange = 100_000;
    public const int NoteMaximumLength = 200;
    public const int MaximumDaysShown = 366;

    public static void EnsureSaleCountIsValid(int count)
    {
        if (count is < 0 or > MaximumBagsPerSale)
            throw new DomainException(ErrorKind.Validation, $"The shopping bags of a sale must be between 0 and {MaximumBagsPerSale}.");
    }

    public static void EnsureStockChangeIsValid(int quantity)
    {
        if (quantity is < 1 or > MaximumBagsPerStockChange)
            throw new DomainException(ErrorKind.Validation, $"Enter a number of bags between 1 and {MaximumBagsPerStockChange:N0}.");
    }
}
