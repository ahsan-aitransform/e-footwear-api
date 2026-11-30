using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using E_Footwear_Api.Routing;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Catalogue;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using static EFootwear.Tests.Sales.SalesTestHelpers;

namespace EFootwear.Tests.Inventory;

/// <summary>The free shopping bags (migration 1508): stock per store, taken out by a sale, put back only when an invoice is voided.</summary>
[Collection(ApiIntegrationCollection.Name)]
public class ShoppingBagApiTests(ApiTestEnvironment environment)
{
    private static readonly string InventoryUrl = TestScenarioBuilder.Url(ApiRoutes.Inventory.Root);
    private static string StockUrl => $"{InventoryUrl}/{ApiRoutes.Inventory.ShoppingBagStock}";
    private static string MovementsUrl => $"{InventoryUrl}/{ApiRoutes.Inventory.ShoppingBagMovements}";
    private static string AdditionsUrl => $"{InventoryUrl}/{ApiRoutes.Inventory.ShoppingBagAdditions}";
    private static string RemovalsUrl => $"{InventoryUrl}/{ApiRoutes.Inventory.ShoppingBagRemovals}";

    private static object Change(Guid storeId, int quantity, string? note = null, Guid? clientTransactionId = null) =>
        new { storeId, quantity, note, clientTransactionId = clientTransactionId ?? Guid.NewGuid() };

    private async Task<(OwnerCompanyScenario Scenario, StockedItem Item, Guid CashAccountId)> NewShopAsync(int bags)
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        var item = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Sandal", 1_000, 10);
        if (bags > 0) await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, AdditionsUrl, Change(scenario.FirstStoreId, bags));
        return (scenario, item, await CashAccountIdAsync(environment, scenario.CompanyId));
    }

    private static Dictionary<string, object?> SaleWithBags(
        Guid storeId, StockedItem item, Guid cashAccountId, int bags, Guid? clientTransactionId = null)
    {
        var body = JsonSerializer.SerializeToElement(SaleBody(
            storeId, [Line(item.VariantId, 1, 1_000)], [CashPayment(cashAccountId, 1_000)], clientTransactionId: clientTransactionId));
        var fields = body.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value);
        fields["shoppingBagCount"] = bags;
        return fields;
    }

    private static async Task<int> BagsAsync(HttpClient client, Guid storeId)
    {
        var stock = await OwnerCompanyScenario.ReadJsonAsync(await client.GetAsync(StockUrl));
        return stock.EnumerateArray().Single(row => row.GetProperty("storeId").GetGuid() == storeId).GetProperty("quantityOnHand").GetInt32();
    }

    [Fact]
    public async Task Adding_and_removing_bags_changes_the_store_once_per_request_and_keeps_the_history()
    {
        var (scenario, _, _) = await NewShopAsync(bags: 0);
        var storeId = scenario.FirstStoreId;
        var addition = Change(storeId, 50, "New packet", Guid.NewGuid());

        Assert.Equal(0, await BagsAsync(scenario.OwnerClient, storeId));
        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, AdditionsUrl, addition);
        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, AdditionsUrl, addition);
        var removed = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, RemovalsUrl, Change(storeId, 5, "Torn"));

        Assert.Equal(45, removed.GetProperty("quantityOnHand").GetInt32());
        Assert.Equal(45, await BagsAsync(scenario.OwnerClient, storeId));
        var history = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync($"{MovementsUrl}?storeId={storeId}"));
        Assert.Equal(2, history.GetProperty("totalCount").GetInt64());
        var latest = history.GetProperty("items")[0];
        Assert.Equal("REMOVED", latest.GetProperty("movementTypeCode").GetString());
        Assert.Equal(-5, latest.GetProperty("quantity").GetInt32());
        Assert.Equal(45, latest.GetProperty("balanceAfter").GetInt32());
        Assert.Equal("Torn", latest.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Removing_more_than_the_stock_removing_without_a_reason_and_a_quantity_of_zero_are_refused()
    {
        var (scenario, _, _) = await NewShopAsync(bags: 3);

        var tooMany = await scenario.OwnerClient.PostAsJsonAsync(RemovalsUrl, Change(scenario.FirstStoreId, 4, "Torn"));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.UnprocessableEntity, tooMany);
        Assert.Equal("Not enough shopping bags: 3 in stock, 4 needed.", await ProblemMessageAsync(tooMany));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.BadRequest, await scenario.OwnerClient.PostAsJsonAsync(RemovalsUrl, Change(scenario.FirstStoreId, 1)));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.BadRequest, await scenario.OwnerClient.PostAsJsonAsync(AdditionsUrl, Change(scenario.FirstStoreId, 0)));
        Assert.Equal(3, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));
    }

    [Fact]
    public async Task A_sale_takes_its_bags_out_once_records_them_without_changing_the_bill_and_a_void_puts_them_back()
    {
        var (scenario, item, cashAccountId) = await NewShopAsync(bags: 10);
        var body = SaleWithBags(scenario.FirstStoreId, item, cashAccountId, 3, Guid.NewGuid());

        var invoice = await PostSaleAsync(scenario.OwnerClient, body);
        await PostSaleAsync(scenario.OwnerClient, body);

        Assert.Equal(3, invoice.GetProperty("shoppingBagCount").GetInt32());
        Assert.Equal(1_000, invoice.GetProperty("netAmount").GetInt64());
        Assert.Equal(7, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));
        var context = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(
            $"{SalesUrl}/{ApiRoutes.Sales.NewSaleEntryContext}?storeId={scenario.FirstStoreId}"));
        Assert.Equal(7, context.GetProperty("shoppingBagStock").GetInt32());

        var voided = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidUrl(invoice.GetProperty("id").GetGuid()), new { reason = "Mistake" });

        Assert.Equal(10, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));
        Assert.Equal(3, voided.GetProperty("invoice").GetProperty("shoppingBagCount").GetInt32());
    }

    [Fact]
    public async Task A_sale_that_needs_more_bags_than_the_store_holds_saves_nothing()
    {
        var (scenario, item, cashAccountId) = await NewShopAsync(bags: 1);

        var response = await scenario.OwnerClient.PostAsJsonAsync(NewSaleUrl, SaleWithBags(scenario.FirstStoreId, item, cashAccountId, 2));

        TestScenarioBuilder.AssertStatus(HttpStatusCode.UnprocessableEntity, response);
        Assert.Equal("Not enough shopping bags: 1 in stock, 2 needed.", await ProblemMessageAsync(response));
        Assert.Equal(0, await InvoiceCountAsync(environment, scenario.CompanyId));
        Assert.Equal(10, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
        Assert.Equal(1, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));
    }

    [Fact]
    public async Task Void_and_re_enter_swaps_the_bags_and_an_exchange_brings_none_back()
    {
        var (scenario, item, cashAccountId) = await NewShopAsync(bags: 4);
        var sale = await PostSaleAsync(scenario.OwnerClient, SaleWithBags(scenario.FirstStoreId, item, cashAccountId, 4));

        // all four are out, and the corrected sale may use them again
        var result = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidAndReenterUrl(sale.GetProperty("id").GetGuid()), new
        {
            voidReason = "Bags were wrong",
            correctedSale = SaleWithBags(scenario.FirstStoreId, item, cashAccountId, 1),
        });
        var corrected = result.GetProperty("correctedInvoice");
        Assert.Equal(1, corrected.GetProperty("shoppingBagCount").GetInt32());
        Assert.Equal(3, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));

        var exchange = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl,
            SameArticleExchangeBody(scenario.FirstStoreId, item, FirstLineId(corrected), 1));

        Assert.Equal(0, exchange.GetProperty("returnInvoice").GetProperty("shoppingBagCount").GetInt32());
        Assert.Equal(3, await BagsAsync(scenario.OwnerClient, scenario.FirstStoreId));
    }

    [Fact]
    public async Task Store_managers_and_cashiers_manage_the_bags_of_their_own_stores()
    {
        var (scenario, item, cashAccountId) = await NewShopAsync(bags: 5);
        var otherStoreId = await scenario.CreateStoreAsync("BAG2");
        // users start with the permissions of their role
        var managerUser = await environment.Scenarios.CreateUserAsync(scenario.OwnerClient, null, RoleCodes.StoreManager, [scenario.FirstStoreId]);
        var manager = await environment.Scenarios.SignInAsync(managerUser.Email, managerUser.TemporaryPassword);
        var cashierUser = await environment.Scenarios.CreateUserAsync(scenario.OwnerClient, null, RoleCodes.CashierSalesman, [scenario.FirstStoreId]);
        var cashier = await environment.Scenarios.SignInAsync(cashierUser.Email, cashierUser.TemporaryPassword);

        await OwnerCompanyScenario.PostJsonAsync(manager, AdditionsUrl, Change(scenario.FirstStoreId, 5));
        var managerStores = await OwnerCompanyScenario.ReadJsonAsync(await manager.GetAsync(StockUrl));
        Assert.Equal(scenario.FirstStoreId, Assert.Single(managerStores.EnumerateArray()).GetProperty("storeId").GetGuid());
        TestScenarioBuilder.AssertStatus(HttpStatusCode.Forbidden, await manager.PostAsJsonAsync(AdditionsUrl, Change(otherStoreId, 5)));

        await OwnerCompanyScenario.PostJsonAsync(cashier, AdditionsUrl, Change(scenario.FirstStoreId, 5));
        await OwnerCompanyScenario.PostJsonAsync(cashier, RemovalsUrl, Change(scenario.FirstStoreId, 1, "Torn"));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.OK, await cashier.GetAsync(MovementsUrl));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.Forbidden, await cashier.PostAsJsonAsync(AdditionsUrl, Change(otherStoreId, 5)));
        await PostSaleAsync(cashier, SaleWithBags(scenario.FirstStoreId, item, cashAccountId, 2));
        Assert.Equal(12, await BagsAsync(cashier, scenario.FirstStoreId));

        var viewer = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Inventory.ShoppingBags.View);
        TestScenarioBuilder.AssertStatus(HttpStatusCode.OK, await viewer.GetAsync(MovementsUrl));
        TestScenarioBuilder.AssertStatus(HttpStatusCode.Forbidden, await viewer.PostAsJsonAsync(RemovalsUrl, Change(scenario.FirstStoreId, 1, "Torn")));
    }
}
