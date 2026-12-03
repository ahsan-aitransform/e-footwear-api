using System.Net;
using System.Net.Http.Json;
using EFootwear.Domain.Security.Permissions;
using EFootwear.Tests.Catalogue;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;
using EFootwear.Tests.Contacts;
using static EFootwear.Tests.Accounting.AccountingTestHelpers;
using static EFootwear.Tests.Sales.SalesTestHelpers;

namespace EFootwear.Tests.Sales;

/// <summary>
/// Exchange Invoice, voiding and "void and re-enter" (docx 5.3, 5.13; Parts 11 and 12). Goods come back only in an exchange and no money is given back.
/// Every returned item names the sale line it brings back, the returnable quantity is checked for the whole request, an exchange is one transaction, and a
/// void puts everything back.
/// </summary>
[Collection(ApiIntegrationCollection.Name)]
public class SaleReturnExchangeAndVoidApiTests(ApiTestEnvironment environment)
{
    private async Task<(OwnerCompanyScenario Scenario, StockedItem Item, CatalogueLookups Lookups)> NewShopAsync(long shelfPrice = 1_000, decimal stock = 10)
    {
        var scenario = await OwnerCompanyScenario.CreateAsync(environment);
        var lookups = await CatalogueTestHelpers.CreateLookupsAsync(scenario.OwnerClient);
        return (scenario, await CreateStockedItemAsync(environment, scenario, lookups, "Ladies Sandal", shelfPrice, stock), lookups);
    }

    // ------------------------------------------------------------ returned items

    private static string ReturnableInvoiceUrl(Guid storeId, long invoiceNumber) =>
        $"{ExchangesUrl}/invoice-by-number?storeId={storeId}&invoiceNumber={invoiceNumber}";

    [Fact]
    public async Task A_partial_return_in_an_exchange_is_linked_to_the_original_and_leaves_the_rest_returnable()
    {
        var (scenario, item, _) = await NewShopAsync();
        var sale = await PostSimpleCashSaleAsync(environment, scenario, item, 3);
        var saleLineId = FirstLineId(sale);

        var found = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(ReturnableInvoiceUrl(scenario.FirstStoreId, 1)));
        Assert.Equal(3, found.GetProperty("lines")[0].GetProperty("returnableQuantity").GetDecimal());

        var exchange = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl, SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 1));

        var returned = exchange.GetProperty("returnInvoice");
        Assert.Equal("RETURN", returned.GetProperty("documentTypeCode").GetString());
        Assert.Equal(-1_000, returned.GetProperty("netAmount").GetInt64());
        Assert.Equal(sale.GetProperty("id").GetGuid(), returned.GetProperty("originalInvoiceId").GetGuid());
        Assert.Equal("Does not fit", returned.GetProperty("lines")[0].GetProperty("returnReason").GetString());
        Assert.Equal(7, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));   // one back, one out
        Assert.Equal(0, await JournalDifferenceAsync(environment, scenario.CompanyId));

        var after = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(ReturnableInvoiceUrl(scenario.FirstStoreId, 1)));
        var line = after.GetProperty("lines")[0];
        Assert.Equal(1, line.GetProperty("alreadyReturnedQuantity").GetDecimal());
        Assert.Equal(2, line.GetProperty("returnableQuantity").GetDecimal());
    }

    [Fact]
    public async Task Returning_more_than_was_sold_returning_twice_or_naming_the_same_line_twice_is_refused()
    {
        var (scenario, item, _) = await NewShopAsync();
        var saleLineId = FirstLineId(await PostSimpleCashSaleAsync(environment, scenario, item, 2));

        var tooMany = await scenario.OwnerClient.PostAsJsonAsync(ExchangesUrl, SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 3));
        Assert.False(tooMany.IsSuccessStatusCode);

        var sameLineTwice = await scenario.OwnerClient.PostAsJsonAsync(ExchangesUrl, ExchangeBody(
            scenario.FirstStoreId, [ReturnedLine(saleLineId, 1.5m), ReturnedLine(saleLineId, 1.5m)], [Line(item.VariantId, 3, 1_000)], []));
        Assert.False(sameLineTwice.IsSuccessStatusCode);
        Assert.Equal(8, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));

        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl, SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 2));
        var afterFullReturn = await scenario.OwnerClient.PostAsJsonAsync(ExchangesUrl, SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 1));
        Assert.False(afterFullReturn.IsSuccessStatusCode);
    }

    [Fact]
    public async Task An_exchange_sent_twice_with_the_same_client_transaction_is_posted_once()
    {
        var (scenario, item, _) = await NewShopAsync();
        var saleLineId = FirstLineId(await PostSimpleCashSaleAsync(environment, scenario, item, 2));
        var body = SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 1, Guid.NewGuid());

        var first = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl, body);
        var second = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl, body);

        Assert.Equal(first.GetProperty("returnInvoice").GetProperty("id").GetGuid(), second.GetProperty("returnInvoice").GetProperty("id").GetGuid());
        Assert.Equal(3L, await InvoiceCountAsync(environment, scenario.CompanyId));
        Assert.Equal(8, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_exchange_for_cheaper_items_is_refused_because_no_money_is_given_back(bool isNamedCustomer)
    {
        var (scenario, oldItem, lookups) = await NewShopAsync(1_000);
        var cheaperItem = await CreateStockedItemAsync(environment, scenario, lookups, "Kids Slipper", 600, 5);
        var cashAccountId = await CashAccountIdAsync(environment, scenario.CompanyId);
        Guid? customerId = isNamedCustomer ? await ContactTestHelpers.CreateCustomerAsync(scenario.OwnerClient, "Chaudhry Bilal") : null;
        var saleLineId = FirstLineId(await PostSaleAsync(scenario.OwnerClient, SaleBody(
            scenario.FirstStoreId, [Line(oldItem.VariantId, 1, 1_000)], [CashPayment(cashAccountId, 1_000)], customerId: customerId)));
        var invoicesBefore = await InvoiceCountAsync(environment, scenario.CompanyId);

        var response = await scenario.OwnerClient.PostAsJsonAsync(ExchangesUrl, ExchangeBody(
            scenario.FirstStoreId, [ReturnedLine(saleLineId, 1)], [Line(cheaperItem.VariantId, 1, 600)], [], customerId: customerId));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("no money back", (await OwnerCompanyScenario.ReadJsonAsync(response)).GetProperty("detail").GetString());
        Assert.Equal(invoicesBefore, await InvoiceCountAsync(environment, scenario.CompanyId));
        Assert.Equal(9, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, oldItem.VariantId));
        Assert.Equal(5, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, cheaperItem.VariantId));
    }

    [Fact]
    public async Task There_is_no_way_to_return_goods_without_an_exchange()
    {
        var (scenario, item, _) = await NewShopAsync();
        var saleLineId = FirstLineId(await PostSimpleCashSaleAsync(environment, scenario, item, 1));

        var response = await scenario.OwnerClient.PostAsJsonAsync($"{SalesUrl}/sale-returns", new { storeId = scenario.FirstStoreId });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        // and the database refuses a return invoice that no exchange belongs to, whoever calls the function
        var refusal = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => environment.Database.ExecuteAsOwnerAsync($"""
            do $$
            begin
                perform set_config('app.company_id', '{scenario.CompanyId}', true);
                perform set_config('app.all_stores', 'on', true);
                perform set_config('app.user_id', (select id::text from sec.users where company_id = '{scenario.CompanyId}' and role_code = 'COMPANY_OWNER' limit 1), true);
                perform sales.post_return_invoice('{scenario.CompanyId}', '{scenario.FirstStoreId}', date '{TestSaleDate}', gen_random_uuid(), null, null,
                    jsonb_build_array(jsonb_build_object('originalLineId', '{saleLineId}', 'quantity', 1)));
            end $$
            """));
        Assert.Contains("only be returned in an exchange", refusal.MessageText);
        Assert.Equal(1L, await InvoiceCountAsync(environment, scenario.CompanyId));
    }

    [Fact]
    public async Task An_exchange_needs_its_own_permission()
    {
        var (scenario, item, _) = await NewShopAsync();
        var saleLineId = FirstLineId(await PostSimpleCashSaleAsync(environment, scenario, item, 1));
        var viewOnly = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Invoice.ExchangeInvoice.View);

        var response = await viewOnly.PostAsJsonAsync(ExchangesUrl, SameArticleExchangeBody(scenario.FirstStoreId, item, saleLineId, 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ------------------------------------------------------------ exchange

    [Fact]
    public async Task An_exchange_returns_the_old_pair_and_sells_the_new_one_in_one_transaction_and_the_customer_pays_the_difference()
    {
        var (scenario, oldItem, lookups) = await NewShopAsync(1_000);
        var newItem = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Loafer", 1_500, 5);
        var cashAccountId = await CashAccountIdAsync(environment, scenario.CompanyId);
        var customerId = await ContactTestHelpers.CreateCustomerAsync(scenario.OwnerClient, "Imran Traders");
        var oldLineId = FirstLineId(await PostSaleAsync(scenario.OwnerClient, SaleBody(
            scenario.FirstStoreId, [Line(oldItem.VariantId, 1, 1_000)], [CashPayment(cashAccountId, 1_000)], customerId: customerId)));

        var exchange = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl, ExchangeBody(
            scenario.FirstStoreId, [ReturnedLine(oldLineId, 1, "Wrong size")], [Line(newItem.VariantId, 1, 1_500)], [CashPayment(cashAccountId, 500)],
            customerId: customerId));

        var returnInvoice = exchange.GetProperty("returnInvoice");
        var saleInvoice = exchange.GetProperty("saleInvoice");
        Assert.Equal(-1_000, returnInvoice.GetProperty("netAmount").GetInt64());
        Assert.Equal(1_500, saleInvoice.GetProperty("netAmount").GetInt64());
        Assert.Equal(saleInvoice.GetProperty("id").GetGuid(), returnInvoice.GetProperty("relatedInvoiceId").GetGuid());
        Assert.Equal(returnInvoice.GetProperty("id").GetGuid(), saleInvoice.GetProperty("relatedInvoiceId").GetGuid());
        Assert.Equal(10, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, oldItem.VariantId));
        Assert.Equal(4, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, newItem.VariantId));
        Assert.Equal(0, await JournalDifferenceAsync(environment, scenario.CompanyId));
        Assert.Equal(0, await CustomerNetBalanceAsync(environment, scenario.CompanyId, customerId));
    }

    [Fact]
    public async Task An_exchange_whose_new_item_is_out_of_stock_posts_neither_half()
    {
        var (scenario, oldItem, lookups) = await NewShopAsync(1_000);
        var newItem = await CreateStockedItemAsync(environment, scenario, lookups, "Gents Boot", 2_000, 0);
        var cashAccountId = await CashAccountIdAsync(environment, scenario.CompanyId);
        var oldLineId = FirstLineId(await PostSimpleCashSaleAsync(environment, scenario, oldItem, 1));
        var invoicesBefore = await InvoiceCountAsync(environment, scenario.CompanyId);
        var customerId = await ContactTestHelpers.CreateCustomerAsync(scenario.OwnerClient, "Nadeem Stores");

        var response = await scenario.OwnerClient.PostAsJsonAsync(ExchangesUrl, ExchangeBody(
            scenario.FirstStoreId, [ReturnedLine(oldLineId, 1)], [Line(newItem.VariantId, 1, 2_000)], [CashPayment(cashAccountId, 1_000)], customerId: customerId));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(invoicesBefore, await InvoiceCountAsync(environment, scenario.CompanyId));
        Assert.Equal(9, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, oldItem.VariantId));
    }

    // ------------------------------------------------------------ void and re-enter

    [Fact]
    public async Task Voiding_a_sale_puts_the_stock_back_keeps_the_invoice_and_lists_it_as_deleted()
    {
        var (scenario, item, _) = await NewShopAsync();
        var sale = await PostSimpleCashSaleAsync(environment, scenario, item, 2);
        var saleId = sale.GetProperty("id").GetGuid();

        var voided = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidUrl(saleId), new { reason = "Wrong customer" });

        Assert.Equal(1, voided.GetProperty("voidedInvoiceCount").GetInt32());
        Assert.Equal("VOID", voided.GetProperty("invoice").GetProperty("statusCode").GetString());
        Assert.Equal("Wrong customer", voided.GetProperty("invoice").GetProperty("voidReason").GetString());
        Assert.Equal(10, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
        Assert.Equal(0, await JournalDifferenceAsync(environment, scenario.CompanyId));

        var deleted = await OwnerCompanyScenario.ReadJsonAsync(await scenario.OwnerClient.GetAsync(DeletedInvoicesUrl));
        Assert.Equal(1, deleted.GetProperty("totalCount").GetInt64());
        Assert.Equal(saleId, deleted.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await scenario.OwnerClient.GetAsync($"{DeletedInvoicesUrl}/{saleId}")).StatusCode);

        var again = await scenario.OwnerClient.PostAsJsonAsync(VoidUrl(saleId), new { reason = "Again" });
        Assert.False(again.IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_sale_with_a_live_exchange_cannot_be_voided_until_the_exchange_is_voided()
    {
        var (scenario, item, _) = await NewShopAsync();
        var sale = await PostSimpleCashSaleAsync(environment, scenario, item, 2);
        var exchange = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, ExchangesUrl,
            SameArticleExchangeBody(scenario.FirstStoreId, item, FirstLineId(sale), 1));

        var refused = await scenario.OwnerClient.PostAsJsonAsync(VoidUrl(sale.GetProperty("id").GetGuid()), new { reason = "Mistake" });
        Assert.False(refused.IsSuccessStatusCode);

        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidUrl(exchange.GetProperty("returnInvoice").GetProperty("id").GetGuid()),
            new { reason = "Exchange was a mistake" });
        Assert.Equal(8, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
        await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidUrl(sale.GetProperty("id").GetGuid()), new { reason = "Mistake" });
        Assert.Equal(10, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
    }

    [Fact]
    public async Task Void_and_re_enter_voids_the_old_sale_and_posts_the_corrected_one_that_points_back_at_it()
    {
        var (scenario, item, _) = await NewShopAsync();
        var cashAccountId = await CashAccountIdAsync(environment, scenario.CompanyId);
        var sale = await PostSimpleCashSaleAsync(environment, scenario, item, 2);

        var result = await OwnerCompanyScenario.PostJsonAsync(scenario.OwnerClient, VoidAndReenterUrl(sale.GetProperty("id").GetGuid()), new
        {
            voidReason = "Quantity was wrong",
            correctedSale = SaleBody(scenario.FirstStoreId, [Line(item.VariantId, 1, 1_000)], [CashPayment(cashAccountId, 1_000)]),
        });

        Assert.Equal("VOID", result.GetProperty("voidedInvoice").GetProperty("statusCode").GetString());
        var corrected = result.GetProperty("correctedInvoice");
        Assert.Equal("POSTED", corrected.GetProperty("statusCode").GetString());
        Assert.Equal(1, corrected.GetProperty("netAmount").GetInt64() / 1_000);
        Assert.Equal(1, corrected.GetProperty("replacesInvoiceNumber").GetInt64());
        Assert.Equal(9, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
        Assert.Equal(0, await JournalDifferenceAsync(environment, scenario.CompanyId));
    }

    [Fact]
    public async Task Voiding_needs_the_delete_permission_and_the_deleted_list_needs_its_own_permission()
    {
        var (scenario, item, _) = await NewShopAsync();
        var sale = await PostSimpleCashSaleAsync(environment, scenario, item, 1);
        var viewer = await scenario.SignInManagerWithPermissionsAsync(PermissionCodes.Invoice.ViewInvoices.View);

        var voidResponse = await viewer.PostAsJsonAsync(VoidUrl(sale.GetProperty("id").GetGuid()), new { reason = "Not allowed" });
        Assert.Equal(HttpStatusCode.Forbidden, voidResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(DeletedInvoicesUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(InvoicesUrl)).StatusCode);
        Assert.Equal(9, await StockOnHandAsync(environment, scenario.CompanyId, scenario.FirstStoreId, item.VariantId));
    }
}
