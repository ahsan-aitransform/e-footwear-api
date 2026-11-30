using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using E_Footwear_Api.Routing;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using static EFootwear.Tests.Catalogue.CatalogueTestHelpers;

namespace EFootwear.Tests.Catalogue;

/// <summary>
/// The price band as an attribute of a size (the band its list sale price falls in): shown and filtered in View Products and the reports, and a
/// filter of the bulk price changes and discounts, which then touch only the sizes in the band.
/// </summary>
[Collection(ApiIntegrationCollection.Name)]
public class PriceBandFilterApiTests(ApiTestEnvironment environment)
{
    /// <summary>"Alpha" has size 27 in the Budget band (900) and size 28 in the Premium band (1200); "Beta" (5000) is in no band.</summary>
    private sealed record Shop(OwnerCompanyScenario Scenario, Guid Budget, Guid Premium, Guid AlphaId, string BarcodeOf27, string BarcodeOf28);

    private async Task<Shop> NewShopAsync()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CreateLookupsAsync(scenario.OwnerClient);
        var budget = await CreateBandAsync(scenario.OwnerClient, "Budget", 0, 999, 1);
        var premium = await CreateBandAsync(scenario.OwnerClient, "Premium", 1000, 1999, 2);
        var alpha = await CreateProductAsync(scenario.OwnerClient, lookups, "Alpha", Variant("27", 500, 900), Variant("28", 500, 1200));
        var beta = await CreateProductAsync(scenario.OwnerClient, lookups, "Beta", Variant("40", 700, 5000));
        var alphaId = alpha.GetProperty("productId").GetGuid();
        var sizes = ReadVariants(await GetProductAsync(scenario.OwnerClient, alphaId));
        foreach (var size in sizes) await SeedStockAsync(environment, scenario.CompanyId, scenario.FirstStoreId, size.VariantId, size.SizeCode == "27" ? 4 : 6);
        var betaSize = ReadVariants(await GetProductAsync(scenario.OwnerClient, beta.GetProperty("productId").GetGuid())).Single();
        await SeedStockAsync(environment, scenario.CompanyId, scenario.FirstStoreId, betaSize.VariantId, 1);
        return new Shop(scenario, budget, premium, alphaId, sizes.Single(size => size.SizeCode == "27").Barcode, sizes.Single(size => size.SizeCode == "28").Barcode);
    }

    private static async Task<Guid> CreateBandAsync(HttpClient client, string name, long minimumPrice, long maximumPrice, int sortOrder) =>
        (await OwnerCompanyScenario.PostJsonAsync(client, PriceBandsUrl, new { name, minimumPrice, maximumPrice, sortOrder, rowVersion = (long?)null })).GetProperty("id").GetGuid();

    private static string[] Texts(JsonElement page, string property) =>
        page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty(property).ValueKind == JsonValueKind.Null ? "" : item.GetProperty(property).GetString()!).ToArray();

    private static async Task<JsonElement> ReadAsync(HttpClient client, string url) => await OwnerCompanyScenario.ReadJsonAsync(await client.GetAsync(url));

    private static async Task<long> ListPriceAsync(Shop shop, string sizeCode) =>
        ReadVariants(await GetProductAsync(shop.Scenario.OwnerClient, shop.AlphaId)).Single(size => size.SizeCode == sizeCode).SalePrice;

    private static async Task<long> TillPriceAsync(Shop shop, string barcode) =>
        (await CheckPriceAsync(shop.Scenario.OwnerClient, barcode, shop.Scenario.FirstStoreId)).GetProperty("effectiveSalePrice").GetInt64();

    [Fact]
    public async Task View_products_shows_the_band_of_each_size_filters_by_it_and_follows_a_price_change()
    {
        var shop = await NewShopAsync();
        var client = shop.Scenario.OwnerClient;

        var all = await ListVariantsAsync(client, "sort=priceBand");
        Assert.Equal(["Budget", "Premium", ""], Texts(all, "priceBandName"));

        var premium = await ListVariantsAsync(client, $"priceBandId={shop.Premium}");
        Assert.Equal(["28"], Texts(premium, "sizeCode"));
        Assert.Equal(1, premium.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await ListVariantsAsync(client, $"priceBandId={Guid.NewGuid()}")).GetProperty("totalCount").GetInt32());

        await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.OldToNew}",
            new { priceType = "SALE", oldPrice = 900, newPrice = 1100 });
        Assert.Equal(["27", "28"], Texts(await ListVariantsAsync(client, $"priceBandId={shop.Premium}"), "sizeCode"));
    }

    [Fact]
    public async Task The_product_report_and_the_stock_on_several_stores_filter_by_band_and_count_only_its_sizes()
    {
        var shop = await NewShopAsync();
        var client = shop.Scenario.OwnerClient;
        var report = $"{ProductsUrl}/{ApiRoutes.Products.Report}";
        var stock = $"{ProductsUrl}/{ApiRoutes.Products.StockByStore}";

        Assert.Equal(["Budget, Premium", ""], Texts(await ReadAsync(client, report), "priceBandName"));
        var premiumReport = await ReadAsync(client, $"{report}?priceBandId={shop.Premium}");
        var row = Assert.Single(premiumReport.GetProperty("items").EnumerateArray());
        Assert.Equal("Premium", row.GetProperty("priceBandName").GetString());
        Assert.Equal(6m, row.GetProperty("stockQuantity").GetDecimal());
        Assert.Equal(1200, row.GetProperty("salePrice").GetInt64());

        Assert.Equal(["Budget", "Premium", ""], Texts(await ReadAsync(client, stock), "priceBandName"));
        Assert.Equal(["27"], Texts(await ReadAsync(client, $"{stock}?priceBandId={shop.Budget}"), "sizeCode"));
    }

    [Fact]
    public async Task Every_company_user_can_list_the_band_choices_but_not_open_the_price_band_screen()
    {
        var shop = await NewShopAsync();
        var cashier = await shop.Scenario.SignInUserWithPermissionsAsync(RoleCodes.CashierSalesman, [shop.Scenario.FirstStoreId], PermissionCodes.Products.ViewProducts.View);

        var options = await ReadAsync(cashier, $"{PriceBandsUrl}/{ApiRoutes.PriceBands.Options}");

        Assert.Equal(["Budget", "Premium"], options.EnumerateArray().Select(option => option.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(["id", "maximumPrice", "minimumPrice", "name"], options[0].EnumerateObject().Select(property => property.Name).Order().ToArray());
        TestScenarioBuilder.AssertStatus(HttpStatusCode.Forbidden, await cashier.GetAsync(PriceBandsUrl));
    }

    [Fact]
    public async Task Bulk_price_changes_limited_to_a_band_touch_only_its_sizes()
    {
        var shop = await NewShopAsync();
        var client = shop.Scenario.OwnerClient;
        var percentage = new { increasePercent = 10, priceBandIds = new[] { shop.Premium } };

        var preview = await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.PercentagePreview}", percentage);
        Assert.Equal(["28"], Texts(preview, "sizeCode"));
        await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.Percentage}", percentage);
        Assert.Equal(900, await ListPriceAsync(shop, "27"));
        Assert.Equal(1320, await ListPriceAsync(shop, "28"));

        var wrongBand = new { priceType = "SALE", oldPrice = 900, newPrice = 950, priceBandId = shop.Premium };
        Assert.Equal(0, (await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.OldToNew}", wrongBand)).GetProperty("changedVariantCount").GetInt32());
        var rightBand = new { priceType = "SALE", oldPrice = 900, newPrice = 950, priceBandId = shop.Budget };
        Assert.Equal(1, (await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.OldToNew}", rightBand)).GetProperty("changedVariantCount").GetInt32());

        await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductPricesUrl}/{ApiRoutes.ProductPrices.NewSalePrice}",
            new { productIds = new[] { shop.AlphaId }, newSalePrice = 1500, priceBandId = shop.Budget });
        Assert.Equal(1500, await ListPriceAsync(shop, "27"));
        Assert.Equal(1320, await ListPriceAsync(shop, "28"));
    }

    [Fact]
    public async Task A_discount_limited_to_a_band_covers_only_its_sizes_and_can_be_replaced_and_removed()
    {
        var shop = await NewShopAsync();
        var client = shop.Scenario.OwnerClient;
        var storeId = shop.Scenario.FirstStoreId;
        object Discount(decimal amount) => new { storeId, discountType = "AMOUNT", discountValue = amount, priceBandIds = new[] { shop.Premium } };

        var preview = await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductDiscountsUrl}/{ApiRoutes.ProductDiscounts.StockRangePreview}", Discount(100));
        Assert.Equal(["Alpha"], Texts(preview, "productName"));
        Assert.Equal(6m, preview.GetProperty("items")[0].GetProperty("stockQuantity").GetDecimal());

        var applied = await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductDiscountsUrl}/{ApiRoutes.ProductDiscounts.StockRange}", Discount(100));
        Assert.Equal(1, applied.GetProperty("affectedProductCount").GetInt32());
        Assert.Equal(1100, await TillPriceAsync(shop, shop.BarcodeOf28));
        Assert.Equal(900, await TillPriceAsync(shop, shop.BarcodeOf27));

        // a new discount replaces the earlier one instead of overlapping it
        var replaced = await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductDiscountsUrl}/{ApiRoutes.ProductDiscounts.StockRange}", Discount(200));
        Assert.Equal(0, replaced.GetProperty("conflictingVariantCount").GetInt32());
        Assert.Equal(1000, await TillPriceAsync(shop, shop.BarcodeOf28));

        await OwnerCompanyScenario.PostJsonAsync(client, $"{ProductDiscountsUrl}/{ApiRoutes.ProductDiscounts.Remove}",
            new { storeId, productIds = new[] { shop.AlphaId }, alsoRestorePreviousSalePrice = false });
        Assert.Equal(1200, await TillPriceAsync(shop, shop.BarcodeOf28));
    }
}
