using System.Net;
using System.Text.Json;
using E_Footwear_Api.Routing;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Catalogue;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using static EFootwear.Tests.Sales.SalesTestHelpers;

namespace EFootwear.Tests.Reports;

/// <summary>
/// The Sales Report and Stock Position. The figures are sums of the posted sale documents and of the stock balances, so each test
/// compares the report with what the tables hold.
/// </summary>
[Collection(ApiIntegrationCollection.Name)]
public class BusinessReportApiTests(ApiTestEnvironment environment)
{
    private static readonly string ReportsUrl = TestScenarioBuilder.Url(ApiRoutes.BusinessReports.Root);
    private const string WholeRange = "fromDate=2020-01-01&toDate=2099-12-31";

    private static async Task<JsonElement> GetAsync(HttpClient client, string relativeUrl) =>
        await OwnerCompanyScenario.ReadJsonAsync(await client.GetAsync($"{ReportsUrl}/{relativeUrl}"));

    /// <summary>Two products: A sells 2 of 10 at 1,000 and B sells 1 of 5 at 500, each as its own cash sale.</summary>
    private async Task<(OwnerCompanyScenario Scenario, StockedItem A, StockedItem B)> ShopWithSalesAsync()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var a = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_000, 10);
        var b = await CreateStockedItemAsync(environment, scenario, lookups, "Kids Shoe", 500, 5);
        await PostSimpleCashSaleAsync(environment, scenario, a, 2);
        await PostSimpleCashSaleAsync(environment, scenario, b, 1);
        return (scenario, a, b);
    }

    [Fact]
    public async Task The_sales_summary_adds_the_posted_sales_of_each_period_and_store()
    {
        var (scenario, _, _) = await ShopWithSalesAsync();
        var cost = await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(cost_amount), 0)::bigint from sales.invoices where company_id = $1", scenario.CompanyId);

        var byDay = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}&groupBy=DAY");
        var rows = byDay.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("DAY", byDay.GetProperty("groupByCode").GetString());
        Assert.Equal(2_500, rows.Sum(row => row.GetProperty("netSalesAmount").GetInt64()));
        Assert.Equal(2_500, rows.Sum(row => row.GetProperty("grossAmount").GetInt64()));
        Assert.Equal(2, rows.Sum(row => row.GetProperty("invoiceCount").GetInt64()));
        Assert.Equal(cost, rows.Sum(row => row.GetProperty("costAmount").GetInt64()));
        Assert.All(rows, row => Assert.Equal(scenario.FirstStoreId, row.GetProperty("storeId").GetGuid()));

        // a month holds the days of that month: the same totals in one row per store
        var byMonth = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}&groupBy=month&storeId={scenario.FirstStoreId}");
        var monthRows = byMonth.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("MONTH", byMonth.GetProperty("groupByCode").GetString());
        Assert.Equal(2_500, monthRows.Sum(row => row.GetProperty("netSalesAmount").GetInt64()));
        Assert.All(monthRows, row => Assert.Equal(1, DateOnly.Parse(row.GetProperty("periodStart").GetString()!).Day));

        // nothing was sold in that time
        var past = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesSummary}?fromDate=2020-01-01&toDate=2020-01-31");
        Assert.Empty(past.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task The_sales_summary_validates_its_filters_and_stays_in_the_callers_stores()
    {
        var (scenario, _, _) = await ShopWithSalesAsync();
        var secondStoreId = await scenario.CreateStoreAsync("S2");
        var secondStoreManager = await scenario.SignInUserWithPermissionsAsync(RoleCodes.StoreManager, [secondStoreId], PermissionCodes.Reports.SaleReport.View);

        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}&groupBy=YEAR")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesSummary}?fromDate=2026-12-01&toDate=2026-11-01")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await secondStoreManager.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}&storeId={scenario.FirstStoreId}")).StatusCode);

        // without a store, row-level security leaves only the store's own sales: none
        var ownView = await OwnerCompanyScenario.ReadJsonAsync(await secondStoreManager.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}"));
        Assert.Empty(ownView.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task Sales_by_group_ranks_the_groups_by_net_sales_and_follows_the_filters()
    {
        var (scenario, a, b) = await ShopWithSalesAsync();

        var report = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesByGroup}?{WholeRange}&dimension=PRODUCT");
        var rows = report.GetProperty("rows").EnumerateArray().ToList();
        Assert.False(report.GetProperty("isTruncated").GetBoolean());
        Assert.Equal([a.ProductId.ToString(), b.ProductId.ToString()], rows.Select(row => row.GetProperty("groupKey").GetString()));
        Assert.Equal(2_000, rows[0].GetProperty("netSalesAmount").GetInt64());
        Assert.Equal(2, rows[0].GetProperty("quantitySold").GetDecimal());
        Assert.Equal(2, report.GetProperty("topGroups").EnumerateArray().First().GetProperty("netQuantity").GetDecimal());

        foreach (var dimension in new[] { "VENDOR", "CATEGORY", "GENDER", "SEASON", "SALESMAN" })
        {
            var grouped = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesByGroup}?{WholeRange}&dimension={dimension}");
            Assert.Equal(2_500, grouped.GetProperty("rows").EnumerateArray().Sum(row => row.GetProperty("netSalesAmount").GetInt64()));
        }

        // a product filter narrows every tab, the summary and the bills included
        var summary = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}&product=sandal");
        Assert.Equal(2_000, summary.GetProperty("rows").EnumerateArray().Sum(row => row.GetProperty("netSalesAmount").GetInt64()));
        var bills = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesInvoices}?{WholeRange}");
        Assert.Equal(2, bills.GetProperty("rows").GetArrayLength());
        var kidsBills = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesInvoices}?{WholeRange}&product=kids");
        Assert.Equal(500, kidsBills.GetProperty("rows").EnumerateArray().Single().GetProperty("netSalesAmount").GetInt64());
        var nobody = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesInvoices}?{WholeRange}&vendorId={Guid.NewGuid()}");
        Assert.Empty(nobody.GetProperty("rows").EnumerateArray());
        var otherBrand = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.SalesInvoices}?{WholeRange}&brandId={Guid.NewGuid()}");
        Assert.Empty(otherBrand.GetProperty("rows").EnumerateArray());

        var options = await GetAsync(scenario.OwnerClient, ApiRoutes.BusinessReports.SalesFilterOptions);
        Assert.NotEmpty(options.GetProperty("categories").EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesByGroup}?{WholeRange}&dimension=COLOUR")).StatusCode);
    }

    [Fact]
    public async Task The_stock_position_values_the_stock_at_cost_and_at_the_sale_price_by_group()
    {
        var (scenario, a, b) = await ShopWithSalesAsync();
        var costValue = await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(round(sum(qty_on_hand * avg_cost)), 0)::bigint from inv.stock_balances where company_id = $1", scenario.CompanyId);

        var byStore = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.StockPosition}?groupBy=STORE");
        var storeRow = byStore.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(scenario.FirstStoreId, storeRow.GetProperty("storeId").GetGuid());
        Assert.Equal(12, storeRow.GetProperty("pieceCount").GetDecimal());                 // 8 of A and 4 of B are left
        Assert.Equal(costValue, storeRow.GetProperty("costValueAmount").GetInt64());
        Assert.Equal(10_000, storeRow.GetProperty("saleValueAmount").GetInt64());          // 8 x 1,000 + 4 x 500

        var byProduct = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.StockPosition}?groupBy=product&storeId={scenario.FirstStoreId}");
        var productRows = byProduct.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("PRODUCT", byProduct.GetProperty("groupByCode").GetString());
        Assert.Equal(["Gents Sandal", "Kids Shoe"], productRows.Select(row => row.GetProperty("groupName").GetString()));
        Assert.Equal(8_000, productRows[0].GetProperty("saleValueAmount").GetInt64());
        Assert.Equal(a.ProductId.ToString(), productRows[0].GetProperty("groupKey").GetString());

        var detail = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.StockPosition}?groupBy=DETAIL");
        var detailRows = detail.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(12, detailRows.Sum(row => row.GetProperty("pieceCount").GetDecimal()));
        Assert.All(detailRows, row => Assert.False(string.IsNullOrEmpty(row.GetProperty("sizeCode").GetString())));
        Assert.All(detailRows, row => Assert.False(string.IsNullOrEmpty(row.GetProperty("barcode").GetString())));

        // a group that no product belongs to leaves nothing; an unknown group is refused
        var otherCategory = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.StockPosition}?categoryId={Guid.NewGuid()}");
        Assert.Empty(otherCategory.GetProperty("rows").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync(
            $"{ReportsUrl}/{ApiRoutes.BusinessReports.StockPosition}?groupBy=COLOUR")).StatusCode);
        _ = b;
    }

    [Fact]
    public async Task Dead_stock_lists_the_products_in_stock_that_sold_less_than_the_minimum_in_the_time_chosen()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var a = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_000, 10);
        var b = await CreateStockedItemAsync(environment, scenario, lookups, "Kids Shoe", 500, 5);
        var never = await CreateStockedItemAsync(environment, scenario, lookups, "Old Slipper", 300, 4);
        await PostSimpleCashSaleAsync(environment, scenario, a, 2);
        await PostSimpleCashSaleAsync(environment, scenario, b, 1);

        // fewer than 1 sold: only the product that never sold
        var notSold = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}");
        var notSoldRow = notSold.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(never.ProductId, notSoldRow.GetProperty("productId").GetGuid());
        Assert.Equal(4, notSoldRow.GetProperty("piecesInStock").GetDecimal());
        Assert.Equal(0, notSoldRow.GetProperty("piecesSold").GetDecimal());
        Assert.Equal(JsonValueKind.Null, notSoldRow.GetProperty("lastSoldOn").ValueKind);
        Assert.Equal(1, notSold.GetProperty("minimumQuantitySold").GetDecimal());

        // fewer than 2 sold: the one that sold 1 as well, with the day it last sold; the one that sold 2 stays out
        var lessThanTwo = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}&minimumQuantitySold=2&storeId={scenario.FirstStoreId}");
        var rows = lessThanTwo.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal([never.ProductId, b.ProductId], rows.Select(row => row.GetProperty("productId").GetGuid()));
        Assert.Equal(1, rows[1].GetProperty("piecesSold").GetDecimal());
        Assert.Equal(4, rows[1].GetProperty("piecesInStock").GetDecimal());
        Assert.NotEqual(JsonValueKind.Null, rows[1].GetProperty("lastSoldOn").ValueKind);
        Assert.DoesNotContain(rows, row => row.GetProperty("productId").GetGuid() == a.ProductId);

        // sales outside the time chosen do not count, but the last sold day still shows
        var pastOnly = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.DeadStock}?fromDate=2020-01-01&toDate=2020-01-31");
        Assert.Equal(3, pastOnly.GetProperty("rows").GetArrayLength());
        var otherGender = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}&genderId={Guid.NewGuid()}");
        Assert.Empty(otherGender.GetProperty("rows").EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}&minimumQuantitySold=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.DeadStock}?fromDate=2026-12-01&toDate=2026-11-01")).StatusCode);

        var nothing = await scenario.SignInManagerWithPermissionsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await nothing.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}")).StatusCode);
        var allowed = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.DeadStockReport.View);
        Assert.Equal(HttpStatusCode.OK, (await allowed.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.DeadStock}?{WholeRange}")).StatusCode);
    }

    [Fact]
    public async Task Stock_aging_splits_the_pieces_in_hand_by_the_days_since_they_arrived()
    {
        var (scenario, a, _) = await ShopWithSalesAsync();

        var fresh = (await GetAsync(scenario.OwnerClient, ApiRoutes.BusinessReports.StockAging)).GetProperty("rows").EnumerateArray()
            .Single(row => row.GetProperty("productId").GetGuid() == a.ProductId);
        Assert.Equal(8, fresh.GetProperty("pieceCount").GetDecimal());
        Assert.Equal(8, fresh.GetProperty("piecesUpTo30").GetDecimal());
        Assert.Equal(0, fresh.GetProperty("costValueOver90Amount").GetInt64());
        Assert.EndsWith("(8)", fresh.GetProperty("sizes").GetString());
        // before anything arrived there was no stock
        var before = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.StockAging}?asOfDate=2020-01-01");
        Assert.Empty(before.GetProperty("rows").EnumerateArray());

        var nothing = await scenario.SignInManagerWithPermissionsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await nothing.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.StockAging}")).StatusCode);
        var allowed = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.AgingReport.View);
        Assert.Equal(HttpStatusCode.OK, (await allowed.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.StockAging}")).StatusCode);
    }

    [Fact]
    public async Task Cut_size_lists_the_articles_a_store_holds_with_a_size_missing()
    {
        var (scenario, a, _) = await ShopWithSalesAsync();
        var full = await GetAsync(scenario.OwnerClient, ApiRoutes.BusinessReports.CutSize);
        Assert.Empty(full.GetProperty("rows").EnumerateArray());

        // a second size of the same article that the store has none of
        await environment.Database.ExecuteAsOwnerAsync(
            "insert into catalog.variants (company_id, product_id, color_id, size_group_id, size_code, barcode) "
            + "select company_id, product_id, color_id, size_group_id, 'XX', barcode || '-XX' from catalog.variants where company_id = $1 and product_id = $2 limit 1",
            scenario.CompanyId, a.ProductId);

        var report = await GetAsync(scenario.OwnerClient, ApiRoutes.BusinessReports.CutSize);
        var row = report.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(a.ProductId, row.GetProperty("productId").GetGuid());
        Assert.Equal("XX", row.GetProperty("missingSizes").GetString());
        Assert.Equal(1, row.GetProperty("missingSizeCount").GetInt32());
        Assert.Equal(2, row.GetProperty("totalSizeCount").GetInt32());
        Assert.Equal(8, row.GetProperty("pieceCount").GetDecimal());
        Assert.EndsWith("(8)", row.GetProperty("availableSizes").GetString());

        var two = await GetAsync(scenario.OwnerClient, $"{ApiRoutes.BusinessReports.CutSize}?minimumMissingSizes=2");
        Assert.Empty(two.GetProperty("rows").EnumerateArray());

        var nothing = await scenario.SignInManagerWithPermissionsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await nothing.GetAsync($"{ReportsUrl}/{ApiRoutes.BusinessReports.CutSize}")).StatusCode);
    }

    [Fact]
    public async Task One_sale_report_permission_covers_every_sales_tab_and_stock_needs_its_own()
    {
        var (scenario, _, _) = await ShopWithSalesAsync();
        var summaryUrl = $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesSummary}?{WholeRange}";
        var productUrl = $"{ReportsUrl}/{ApiRoutes.BusinessReports.SalesByGroup}?{WholeRange}&dimension=PRODUCT";
        var stockUrl = $"{ReportsUrl}/{ApiRoutes.BusinessReports.StockPosition}";

        var nothing = await scenario.SignInManagerWithPermissionsAsync();
        foreach (var url in new[] { summaryUrl, productUrl, stockUrl })
            Assert.Equal(HttpStatusCode.Forbidden, (await nothing.GetAsync(url)).StatusCode);

        var summaryOnly = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.SaleReport.View);
        Assert.Equal(HttpStatusCode.OK, (await summaryOnly.GetAsync(summaryUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await summaryOnly.GetAsync(productUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await summaryOnly.GetAsync(stockUrl)).StatusCode);

        var stockOnly = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.StockValueReport.View);
        Assert.Equal(HttpStatusCode.OK, (await stockOnly.GetAsync(stockUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stockOnly.GetAsync(summaryUrl)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await scenario.PlatformClient.GetAsync(summaryUrl)).StatusCode);
    }
}
