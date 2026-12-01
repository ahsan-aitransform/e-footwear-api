using EFootwear.Domain.Common;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;

namespace EFootwear.Tests.Security;

/// <summary>Exporting anything, managing prices and discounts, and printing the stock of all stores, is the company owner's alone.</summary>
public class OwnerOnlyPermissionsTests
{
    [Theory]
    [InlineData("PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.PRINT")]
    [InlineData("PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.EXPORT")]
    [InlineData("PRICE_CHANGE")]
    [InlineData("DISCOUNT_MANUAL")]
    [InlineData("INVOICE.NEW_SALE.GIVE_DISCOUNT")]
    [InlineData("PRODUCTS.NEW_PRODUCT.CHANGE_SELLING_PRICE")]
    [InlineData("PRODUCTS.CHANGE_DISCOUNTS.EDIT")]
    [InlineData("PRODUCTS.CHANGE_DISCOUNTS.VIEW")]
    [InlineData("PRODUCTS.PRICE_BANDS.EDIT")]
    [InlineData("SETTINGS.SPECIAL_OFFERS.ADD")]
    [InlineData("PROMOTIONS.PROMOTION_CONFLICT_RESOLUTION.APPROVE")]
    [InlineData("INVOICE.STOCK_AUDIT.APPROVE")]
    [InlineData("INVOICE.VIEW_INVOICES.EXPORT")]
    [InlineData("REPORTS.TRIAL_BALANCE.EXPORT")]
    [InlineData("PRODUCTS.PRICE_BANDS.EXPORT")]
    public void An_owner_only_permission_cannot_be_granted(string permissionCode)
    {
        Assert.True(OwnerOnlyPermissions.Contains(permissionCode));
        Assert.Throws<DomainException>(() => PermissionGrantRules.EnsureNotOwnerOnly([permissionCode]));
    }

    [Theory]
    [InlineData("PRODUCTS.NEW_PRODUCT.ADD")]
    [InlineData("PRODUCTS.PRICE_BANDS.VIEW")]
    [InlineData("PRODUCTS.PRICE_CHECK.VIEW")]
    [InlineData("PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.VIEW")]
    [InlineData("SALE_CREATE")]
    [InlineData("INVOICE.NEW_SALE.ADD")]
    [InlineData("INVOICE.VIEW_INVOICES.PRINT")]
    public void Selling_adding_products_and_looking_up_prices_stay_open_to_others(string permissionCode) =>
        Assert.False(OwnerOnlyPermissions.Contains(permissionCode));

    [Theory]
    [InlineData(RoleCodes.StoreManager)]
    [InlineData(RoleCodes.CashierSalesman)]
    public void Managers_and_cashiers_start_with_the_view_of_the_stock_of_all_stores(string roleCode) =>
        Assert.Contains("PRODUCTS.PRODUCTS_STOCK_WITH_SIZES_ON_MULTIPLE_STORES.VIEW", DefaultRolePermissionTemplates.PermissionCodesForRole(roleCode));

    [Fact]
    public void Every_export_permission_of_the_catalog_is_the_owners_alone()
    {
        var exportCodes = PermissionCatalog.AllEntries.Where(entry => entry.Action.ActionCode == PermissionActionCodes.Export)
            .Select(entry => entry.Action.PermissionCode).ToList();

        Assert.NotEmpty(exportCodes);
        Assert.All(exportCodes, code => Assert.True(OwnerOnlyPermissions.Contains(code), code));
    }

    [Fact]
    public void No_suggested_role_but_the_owner_gets_an_owner_only_permission()
    {
        foreach (var roleCode in new[] { RoleCodes.StoreManager, RoleCodes.CashierSalesman, RoleCodes.Accountant })
            Assert.DoesNotContain(DefaultRolePermissionTemplates.PermissionCodesForRole(roleCode), OwnerOnlyPermissions.Contains);
    }
}
