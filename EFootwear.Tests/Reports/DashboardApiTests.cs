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

[Collection(ApiIntegrationCollection.Name)]
public class DashboardApiTests(ApiTestEnvironment environment)
{
    private static readonly string DashboardUrl = TestScenarioBuilder.Url(ApiRoutes.Dashboard.Root);

    private static async Task<JsonElement> GetAsync(HttpClient client, string query = "") =>
        await OwnerCompanyScenario.ReadJsonAsync(await client.GetAsync($"{DashboardUrl}{query}"));

    [Fact]
    public async Task Each_role_gets_only_its_own_parts_of_the_dashboard()
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var item = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_000, 10);
        await PostSimpleCashSaleAsync(environment, scenario, item, 2);

        var owner = await GetAsync(scenario.OwnerClient, "?fromDate=2020-01-01&toDate=2099-12-31");
        Assert.Equal(2_000, owner.GetProperty("sales").GetProperty("netSalesAmount").GetInt64());
        Assert.Equal(1, owner.GetProperty("sales").GetProperty("billCount").GetInt64());
        Assert.Equal(JsonValueKind.Number, owner.GetProperty("sales").GetProperty("costAmount").ValueKind);
        Assert.Equal(8, owner.GetProperty("stock").GetProperty("pieceCount").GetDecimal());
        Assert.Single(owner.GetProperty("topProducts").EnumerateArray());
        Assert.Equal(0, owner.GetProperty("approvals").GetProperty("claimCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, owner.GetProperty("ownSales").ValueKind);

        var manager = await GetAsync(await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Reports.SaleReport.View, PermissionCodes.Reports.StockValueReport.View));
        Assert.Equal(JsonValueKind.Null, manager.GetProperty("sales").GetProperty("costAmount").ValueKind);
        Assert.Equal(JsonValueKind.Null, manager.GetProperty("stock").GetProperty("costValueAmount").ValueKind);
        Assert.Equal(JsonValueKind.Null, manager.GetProperty("cutSizeArticleCount").ValueKind);

        var accountant = await GetAsync(await scenario.SignInUserWithPermissionsAsync(RoleCodes.Accountant, [scenario.FirstStoreId],
            PermissionCodes.Voucher.CashAndBankBalances.View, PermissionCodes.HumanResources.SalaryPayments.View));
        Assert.Equal(JsonValueKind.Object, accountant.GetProperty("cash").ValueKind);
        Assert.Equal(0, accountant.GetProperty("unpaidSalary").GetProperty("amount").GetInt64());
        Assert.Equal(JsonValueKind.Null, accountant.GetProperty("stock").ValueKind);
        Assert.Equal(JsonValueKind.Null, accountant.GetProperty("sales").ValueKind);

        // a cashier sees only what they sold themselves: here nothing, and no commission without a staff record
        var cashier = await GetAsync(await scenario.SignInUserWithPermissionsAsync(RoleCodes.CashierSalesman, [scenario.FirstStoreId]));
        Assert.Equal(0, cashier.GetProperty("ownSales").GetProperty("billCount").GetInt64());
        Assert.Equal(JsonValueKind.Null, cashier.GetProperty("ownSales").GetProperty("commissionAmount").ValueKind);
        Assert.Equal(JsonValueKind.Null, cashier.GetProperty("sales").ValueKind);

        var past = await GetAsync(scenario.OwnerClient, "?fromDate=2020-01-01&fromTime=00:00&toDate=2020-01-31&toTime=23:59");
        Assert.Equal(0, past.GetProperty("sales").GetProperty("netSalesAmount").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await scenario.OwnerClient.GetAsync($"{DashboardUrl}?fromDate=2026-12-01&toDate=2026-11-01")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await scenario.PlatformClient.GetAsync(DashboardUrl)).StatusCode);
    }
}
