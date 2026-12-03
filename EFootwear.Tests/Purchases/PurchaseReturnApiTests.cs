using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using E_Footwear_Api.Routing;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Catalogue;
using EFootwear.Tests.Contacts;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using static EFootwear.Tests.Sales.SalesTestHelpers;

namespace EFootwear.Tests.Purchases;

/// <summary>Purchase Return: goods go back to a vendor. The stock goes down at the store's average cost, the vendor is credited with the same value, and the report lists the returned sizes.</summary>
[Collection(ApiIntegrationCollection.Name)]
public class PurchaseReturnApiTests(ApiTestEnvironment environment)
{
    private static readonly string ReturnsUrl = TestScenarioBuilder.Url(ApiRoutes.PurchaseReturns.Root);
    private static readonly string ReportUrl = $"{ReturnsUrl}/{ApiRoutes.PurchaseReturns.Report}?fromDate=2020-01-01&toDate=2099-12-31";

    private async Task<(OwnerCompanyScenario Scenario, StockedItem Item, Guid VendorId)> NewShopAsync(decimal stock = 10)
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var item = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_000, stock);
        await environment.Database.ExecuteAsOwnerAsync(
            "update inv.stock_balances set avg_cost = 400 where company_id = $1 and variant_id = $2", scenario.CompanyId, item.VariantId);
        var vendorId = await ContactTestHelpers.CreateVendorAsync(scenario.OwnerClient, "Star Traders");
        return (scenario, item, vendorId);
    }

    private static object ReturnBody(Guid storeId, Guid vendorId, IReadOnlyList<object> lines, Guid? clientTransactionId = null) =>
        new { storeId, vendorId, returnDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), clientTransactionId = clientTransactionId ?? Guid.NewGuid(), vendorReference = "CN-7", note = "Damaged", lines };

    private static object ReturnLine(Guid variantId, decimal quantity) => new { variantId, quantity };

    [Fact]
    public async Task A_return_takes_the_pieces_out_of_the_store_at_average_cost_and_credits_the_vendor()
    {
        var (scenario, item, vendorId) = await NewShopAsync();

        var posted = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ReturnsUrl, ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 3)]));

        Assert.Equal(1, posted.GetProperty("documentNumber").GetInt64());
        Assert.Equal(3, posted.GetProperty("totalQuantity").GetDecimal());
        Assert.Equal(1_200, posted.GetProperty("totalAmount").GetInt64());
        var line = posted.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(400, line.GetProperty("unitCostAmount").GetInt64());
        Assert.Equal(1_200, line.GetProperty("amountAmount").GetInt64());
        Assert.Equal(7, await environment.Database.QueryScalarAsOwnerAsync<decimal>(
            "select qty_on_hand from inv.stock_balances where company_id = $1 and variant_id = $2", scenario.CompanyId, item.VariantId));
        Assert.Equal(1, await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select count(*) from inv.stock_ledger where company_id = $1 and doc_type = 'PURCHASE_RETURN' and qty = -3", scenario.CompanyId));
        // the database books Dr vendor payable / Cr stock for the same value
        Assert.Equal(1_200, await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(debit), 0)::bigint from acct.journal_lines l join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id where e.company_id = $1 and e.source_type = 'PURCHASE_RETURN' and l.vendor_id = $2",
            scenario.CompanyId, vendorId));

        var read = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync($"{ReturnsUrl}/{posted.GetProperty("id").GetGuid()}"));
        Assert.Equal("Star Traders", read.GetProperty("vendorName").GetString());
        Assert.Equal("CN-7", read.GetProperty("vendorReference").GetString());
    }

    [Fact]
    public async Task Sending_the_same_return_twice_posts_it_once_and_a_return_beyond_the_stock_is_refused()
    {
        var (scenario, item, vendorId) = await NewShopAsync(stock: 5);
        var transactionId = Guid.NewGuid();
        var body = ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 2)], transactionId);

        var first = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ReturnsUrl, body);
        var second = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ReturnsUrl, body);
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(3, await environment.Database.QueryScalarAsOwnerAsync<decimal>(
            "select qty_on_hand from inv.stock_balances where company_id = $1 and variant_id = $2", scenario.CompanyId, item.VariantId));

        var tooMany = await scenario.OwnerClient.PostAsJsonAsync(ReturnsUrl, ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 4)]));
        Assert.False(tooMany.IsSuccessStatusCode);
        Assert.Equal(3, await environment.Database.QueryScalarAsOwnerAsync<decimal>(
            "select qty_on_hand from inv.stock_balances where company_id = $1 and variant_id = $2", scenario.CompanyId, item.VariantId));

        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.PostAsJsonAsync(ReturnsUrl, ReturnBody(scenario.FirstStoreId, vendorId, []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.PostAsJsonAsync(ReturnsUrl, ReturnBody(scenario.FirstStoreId, Guid.Empty, [ReturnLine(item.VariantId, 1)]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.PostAsJsonAsync(ReturnsUrl, ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 0)]))).StatusCode);
    }

    [Fact]
    public async Task The_report_lists_the_returned_sizes_by_vendor_and_date_and_needs_its_own_permission()
    {
        var (scenario, item, vendorId) = await NewShopAsync();
        var otherVendorId = await ContactTestHelpers.CreateVendorAsync(scenario.OwnerClient, "Moon Traders");
        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ReturnsUrl, ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 2)]));
        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ReturnsUrl, ReturnBody(scenario.FirstStoreId, otherVendorId, [ReturnLine(item.VariantId, 1)]));

        var all = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(ReportUrl));
        var rows = all.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(3, rows.Sum(row => row.GetProperty("quantity").GetDecimal()));
        Assert.Equal(1_200, rows.Sum(row => row.GetProperty("amountAmount").GetInt64()));
        Assert.False(all.GetProperty("isTruncated").GetBoolean());

        var byVendor = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync($"{ReportUrl}&vendorId={otherVendorId}"));
        var row = byVendor.GetProperty("rows").EnumerateArray().Single();
        Assert.Equal("Moon Traders", row.GetProperty("vendorName").GetString());
        Assert.Equal(1, row.GetProperty("quantity").GetDecimal());

        var past = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync($"{ReturnsUrl}/{ApiRoutes.PurchaseReturns.Report}?fromDate=2020-01-01&toDate=2020-01-31"));
        Assert.Empty(past.GetProperty("rows").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync($"{ReturnsUrl}/{ApiRoutes.PurchaseReturns.Report}?fromDate=2026-12-01&toDate=2026-11-01")).StatusCode);

        var nothing = await scenario.SignInManagerWithPermissionsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await nothing.GetAsync(ReportUrl)).StatusCode);
        var reportOnly = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.PurchaseReturnReport.View);
        Assert.Equal(HttpStatusCode.OK, (await reportOnly.GetAsync(ReportUrl)).StatusCode);
    }

    [Fact]
    public async Task Saving_needs_the_screen_permission_and_the_legacy_purchase_code()
    {
        var (scenario, item, vendorId) = await NewShopAsync();
        var body = ReturnBody(scenario.FirstStoreId, vendorId, [ReturnLine(item.VariantId, 1)]);
        var viewOnly = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Invoice.PurchaseReturn.View);
        var noLegacy = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Invoice.PurchaseReturn.View, PermissionCodes.Invoice.PurchaseReturn.Add);
        var allowed = await scenario.SignInManagerWithPermissionsAsync(
            PermissionCodes.Invoice.PurchaseReturn.View, PermissionCodes.Invoice.PurchaseReturn.Add, PermissionCodes.RestrictedOperations.Purchases.PurchaseCreate);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewOnly.PostAsJsonAsync(ReturnsUrl, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noLegacy.PostAsJsonAsync(ReturnsUrl, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await allowed.PostAsJsonAsync(ReturnsUrl, body)).StatusCode);
    }
}
