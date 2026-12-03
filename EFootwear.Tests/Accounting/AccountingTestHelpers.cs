using System.Net.Http.Json;
using System.Text.Json;
using EFootwear.Tests.Infrastructure;
using EFootwear.Tests.MasterData;

namespace EFootwear.Tests.Accounting;

/// <summary>Shared helpers of the account, period and cash tests: account lookups and a minimal purchase invoice.</summary>
public static class AccountingTestHelpers
{
    public static async Task<Guid> AccountIdAsync(ApiTestEnvironment environment, Guid companyId, string accountCode) =>
        await environment.Database.QueryScalarAsOwnerAsync<Guid>(
            "select id from acct.accounts where company_id = $1 and code = $2", companyId, accountCode);

    /// <summary>The cash account of the company's first store (created by the store trigger).</summary>
    public static Task<Guid> FirstStoreCashAccountIdAsync(ApiTestEnvironment environment, Guid companyId) =>
        AccountIdAsync(environment, companyId, "CASH-S1");

    public static async Task<long> JournalDifferenceAsync(ApiTestEnvironment environment, Guid companyId) =>
        await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(debit) - sum(credit), 0)::bigint from acct.journal_lines where company_id = $1", companyId);

    public static async Task<long> NetBalanceOfAccountAsync(ApiTestEnvironment environment, Guid companyId, Guid accountId) =>
        await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(debit - credit), 0)::bigint from acct.journal_lines where company_id = $1 and account_id = $2", companyId, accountId);

    public static async Task<long> VendorNetBalanceAsync(ApiTestEnvironment environment, Guid companyId, Guid vendorId) =>
        await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(debit - credit), 0)::bigint from acct.journal_lines where company_id = $1 and vendor_id = $2", companyId, vendorId);

    public static async Task<long> CustomerNetBalanceAsync(ApiTestEnvironment environment, Guid companyId, Guid customerId) =>
        await environment.Database.QueryScalarAsOwnerAsync<long>(
            "select coalesce(sum(debit - credit), 0)::bigint from acct.journal_lines where company_id = $1 and customer_id = $2", companyId, customerId);

    /// <summary>A balanced two-line journal entry made directly in the database: money into one account out of another, or out of a customer or vendor.</summary>
    public static async Task PostJournalAsync(
        ApiTestEnvironment environment, Guid companyId, Guid storeId, string entryDate, Guid debitAccountId, Guid creditAccountId, long amount) =>
        await environment.Database.ExecuteAsOwnerAsync("""
            with entry as (
                insert into acct.journal_entries (company_id, id, entry_date, store_id, source_type, source_id, description)
                values ($1, $2, $3::text::date, $4, 'OPENING', $2, 'Entry for a test') returning id
            )
            insert into acct.journal_lines (company_id, entry_id, entry_date, line_no, store_id, account_id, debit, credit)
            select $1, $2, $3::text::date, line.line_no, $4, line.account_id, line.debit, line.credit
              from entry, (values (1, $5::uuid, $7::bigint, 0::bigint), (2, $6::uuid, 0::bigint, $7::bigint)) as line(line_no, account_id, debit, credit)
            """, companyId, Guid.NewGuid(), entryDate, storeId, debitAccountId, creditAccountId, amount);

    public static async Task<string> ErrorCodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString()!;
}
