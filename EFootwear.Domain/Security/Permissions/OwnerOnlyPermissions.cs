namespace EFootwear.Domain.Security.Permissions;

/// <summary>
/// SINGLE SOURCE OF TRUTH for what is the company owner's alone. These permissions cannot be given to a user or a role template, and are
/// ignored for anyone but the owner:
///   * exporting, on every screen;
///   * the screens that manage prices, discounts and promotions: nobody else may even open them;
///   * printing Products Stock with Sizes on Multiple Stores (others may be given the View of it);
///   * changing price bands (reading them stays open, the commission rules choose from them);
///   * a price change or discount on a sale, and changing a selling price on a product;
///   * approving a stock audit (or sending it back): others count and ask for approval.
/// Migrations 1503 to 1505, 1513 and 1516 removed the grants that existed; the database functions of a sale read the same rows, so the till follows.
/// </summary>
public static class OwnerOnlyPermissions
{
    /// <summary>Screens nobody but the owner may even open.</summary>
    private static readonly string[] ClosedScreenPrefixes =
    [
        "PRODUCTS.CHANGE_PRICES_OLD_TO_NEW.", "PRODUCTS.CHANGE_PRICES_BY_PERCENTAGE.", "PRODUCTS.CHANGE_DISCOUNTS.", "PRODUCTS.PRODUCT_DISCOUNTS.",
        "PRODUCTS.PRODUCT_DISCOUNTS_ON_MULTIPLE_STORES.", "PRODUCTS.REMOVE_DISCOUNTS_AND_REVERSE_PRICE.",
        "SETTINGS.DEALS.", "SETTINGS.SPECIAL_OFFERS.", "SETTINGS.SPECIAL_OFFER_DETAILS.", "SETTINGS.SALE_ON_STORES.", "SETTINGS.SALE_ON_CATEGORIES.",
        "PROMOTIONS.",
    ];

    /// <summary>Screens others may read (view, print) but not change.</summary>
    private static readonly string[] ReadOnlyForOthersPrefixes = ["PRODUCTS.PRICE_BANDS."];

    /// <summary>Screens others may only look at: no printing.</summary>
    private static readonly string[] ViewOnlyForOthersPrefixes = ["PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES."];

    private static readonly string[] SinglePermissions = ["PRICE_CHANGE", "DISCOUNT_MANUAL", "DISCOUNT_APPROVE", "INVOICE.STOCK_AUDIT.APPROVE"];
    private static readonly string[] PriceActionSuffixes = [".CHANGE_SELLING_PRICE", ".GIVE_DISCOUNT"];
    private const string ViewActionSuffix = ".VIEW";
    private const string ExportActionSuffix = ".EXPORT";
    private static readonly string[] ReadingActionSuffixes = [".VIEW", ".PRINT"];

    public static bool Contains(string permissionCode) =>
        permissionCode.EndsWith(ExportActionSuffix, StringComparison.Ordinal)
        || ClosedScreenPrefixes.Any(prefix => permissionCode.StartsWith(prefix, StringComparison.Ordinal))
        || SinglePermissions.Contains(permissionCode, StringComparer.Ordinal)
        || (ViewOnlyForOthersPrefixes.Any(prefix => permissionCode.StartsWith(prefix, StringComparison.Ordinal))
            && !permissionCode.EndsWith(ViewActionSuffix, StringComparison.Ordinal))
        || PriceActionSuffixes.Any(suffix => permissionCode.EndsWith(suffix, StringComparison.Ordinal))
        || (ReadOnlyForOthersPrefixes.Any(prefix => permissionCode.StartsWith(prefix, StringComparison.Ordinal))
            && !ReadingActionSuffixes.Any(suffix => permissionCode.EndsWith(suffix, StringComparison.Ordinal)));
}
