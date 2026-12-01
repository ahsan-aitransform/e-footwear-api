using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Accounting.Abstractions;
using EFootwear.BLL.Accounting.Contracts;
using EFootwear.BLL.Common;
using EFootwear.DAL.Common;
using EFootwear.DAL.Persistence;
using EFootwear.Domain.Accounting;
using EFootwear.Domain.Contacts;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Accounting.Repositories;

/// <summary>
/// The account reports. Figures come from the journal, limited to the entries saved in the asked time (read on the company's clock) and, by row-level
/// security, to the caller's stores. Every report checks the REPORT_ACCOUNTS permission inside the database. Rows are joined one to one, so amounts are
/// never multiplied by a join.
/// </summary>
public sealed class AccountReportRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IAccountReportRepository
{
    private const string AccountPermissionCode = "REPORT_ACCOUNTS";
    private const string SalaryExpenseRole = "SALARY_EXPENSE";

    // The journal lines of the company with their entry and the company's clock. Parameter 0 is the company; each report adds its conditions.
    private const string JournalFrom = """
        from acct.journal_lines l
        join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id and e.entry_date = l.entry_date
        join platform.companies co on co.id = l.company_id
        where l.company_id = {0}
        """;

    // Parameters: 0 company, 1 from, 2 before, 3 store, 4 type (voucher type or source). A voucher entry carries its voucher type; the reversal entry of
    // a voided voucher keeps its own source (VOUCHER_VOID) but shows the voucher number.
    private const string GeneralJournalSelection = """
        with journal as (
            select e.id as entry_id, e.entry_date, e.posted_at, l.line_no, e.store_id, st.name as store_name, a.code as account_code, a.name as account_name,
                   coalesce(cu.name, ve.name, sf.name) as contact_name, case when e.source_type = 'VOUCHER' then v.voucher_type else e.source_type end as type_code,
                   v.voucher_no, coalesce(l.description, e.description) as description, l.debit, l.credit,
                   to_char(timezone(co.timezone, e.posted_at), 'YYYY-MM-DD HH24:MI') as saved_at
              from acct.journal_lines l
              join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id and e.entry_date = l.entry_date
              join platform.companies co on co.id = l.company_id
              join acct.accounts a on a.company_id = l.company_id and a.id = l.account_id
              join core.stores st on st.company_id = e.company_id and st.id = e.store_id
              left join contacts.customers cu on cu.company_id = l.company_id and cu.id = l.customer_id
              left join contacts.vendors ve on ve.company_id = l.company_id and ve.id = l.vendor_id
              left join contacts.staff sf on sf.company_id = l.company_id and sf.id = l.staff_id
              left join acct.vouchers v on v.company_id = e.company_id and v.id = e.source_id and e.source_type in ('VOUCHER', 'VOUCHER_VOID')
             where l.company_id = {0}
               and (cast({1} as timestamp) is null or timezone(co.timezone, e.posted_at) >= cast({1} as timestamp))
               and (cast({2} as timestamp) is null or timezone(co.timezone, e.posted_at) < cast({2} as timestamp))
               and (cast({3} as uuid) is null or e.store_id = cast({3} as uuid))
        )
        """;

    // The dropdown of the reports. With a store chosen it offers the accounts of that store only. The salary expense account each store has is not offered.
    public async Task<IReadOnlyList<AccountLookupItemResponse>> SearchAccountsAsync(
        string? searchText, string? mainTypeCode, string? groupCode, Guid? storeId, int limit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var pattern = searchText is null ? null : LikePattern.Contains(searchText);

        var rows = await databaseContext.Database.SqlQuery<AccountRow>($"""
            select a.id as "AccountId", a.code as "Code", a.name as "Title", a.main_type as "MainTypeCode", a.group_code as "GroupCode",
                   coalesce(g.name, 'Group ' || a.group_code) as "GroupTitle", a.store_id as "StoreId", s.name as "StoreName"
              from acct.accounts a
              join core.stores s on s.company_id = a.company_id and s.id = a.store_id
              left join acct.account_groups g on g.company_id = a.company_id and g.group_code = a.group_code
             where a.company_id = {companyId}
               and coalesce(a.system_role, '') <> {SalaryExpenseRole}
               and (cast({storeId} as uuid) is null or a.store_id = cast({storeId} as uuid))
               and ({mainTypeCode}::text is null or a.main_type = {mainTypeCode})
               and ({groupCode}::text is null or a.group_code = {groupCode})
               and ({pattern}::text is null or a.code ilike {pattern} escape '\' or a.name ilike {pattern} escape '\')
             order by a.name, a.code
             limit {limit}
            """).ToListAsync(cancellationToken);
        return rows.Select(ToLookupItem).ToList();
    }

    public async Task<AccountLookupItemResponse?> FindAccountAsync(Guid? accountId, string? accountCode, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var rows = await databaseContext.Database.SqlQuery<AccountRow>($"""
            select a.id as "AccountId", a.code as "Code", a.name as "Title", a.main_type as "MainTypeCode", a.group_code as "GroupCode",
                   coalesce(g.name, 'Group ' || a.group_code) as "GroupTitle", a.store_id as "StoreId", s.name as "StoreName"
              from acct.accounts a
              join core.stores s on s.company_id = a.company_id and s.id = a.store_id
              left join acct.account_groups g on g.company_id = a.company_id and g.group_code = a.group_code
             where a.company_id = {companyId}
               and (({accountId}::uuid is not null and a.id = {accountId}) or ({accountCode}::text is not null and a.code = {accountCode}))
             limit 1
            """).ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : ToLookupItem(rows[0]);
    }

    // With a store chosen, only the types and heads that store has accounts in (the salary expense account does not count). Vendors and staff are always
    // offered: they do not belong to the chart of a store.
    public async Task<IReadOnlyList<AccountBalanceTypeOptionResponse>> ListBalanceTypeOptionsAsync(Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var groups = await databaseContext.AccountGroups.AsNoTracking()
            .Where(group => group.CompanyId == companyId).OrderBy(group => group.GroupCode)
            .Select(group => new { group.GroupCode, group.Name }).ToListAsync(cancellationToken);
        var mainTypes = AccountMainTypes.All.AsEnumerable();
        if (storeId is not null)
        {
            var storeAccounts = await databaseContext.GeneralLedgerAccounts.AsNoTracking()
                .Where(account => account.CompanyId == companyId && account.StoreId == storeId
                                  && (account.SystemRole == null || account.SystemRole != SalaryExpenseRole))
                .Select(account => new { account.MainTypeCode, account.GroupCode }).ToListAsync(cancellationToken);
            mainTypes = mainTypes.Where(mainType => storeAccounts.Any(account => account.MainTypeCode == mainType.Code));
            groups = groups.Where(group => storeAccounts.Any(account => account.GroupCode == group.GroupCode)).ToList();
        }

        var options = new List<AccountBalanceTypeOptionResponse>();
        options.AddRange(mainTypes.Select(mainType =>
            new AccountBalanceTypeOptionResponse(AccountReportRules.MainTypeFilterPrefix + mainType.Code, mainType.DisplayName)));
        options.AddRange(groups.Select(group =>
            new AccountBalanceTypeOptionResponse(AccountReportRules.GroupFilterPrefix + group.GroupCode, group.Name)));
        options.Add(new AccountBalanceTypeOptionResponse(AccountReportRules.ContactsFilterPrefix + ContactKindCodes.Vendor, "Vendors"));
        options.Add(new AccountBalanceTypeOptionResponse(AccountReportRules.ContactsFilterPrefix + ContactKindCodes.Staff, "Staff"));
        return options;
    }

    public async Task<AccountLedgerResponse> GetLedgerAsync(
        AccountLookupItemResponse account, DateOnly fromDate, DateOnly toDate, SavedTimeRange savedRange, Guid? storeId, bool includeDescriptions,
        PageRequest pageRequest, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        await RequireReportPermissionAsync(databaseContext, cancellationToken);
        // Parameters: 0 company, 1 account, 2 store, 3 from, 4 before.
        object?[] parameters =
        [
            currentUser.CompanyId, account.AccountId, (object?)storeId ?? DBNull.Value, (object?)savedRange.From ?? DBNull.Value,
            (object?)savedRange.Before ?? DBNull.Value,
        ];
        const string ofAccount = " and l.account_id = {1} and (cast({2} as uuid) is null or l.store_id = cast({2} as uuid))";
        const string inRange = " and timezone(co.timezone, e.posted_at) >= cast({3} as timestamp) and timezone(co.timezone, e.posted_at) < cast({4} as timestamp)";

        var openingBalance = await databaseContext.Database.SqlQueryRaw<long>(
            "select cast(coalesce(sum(l.debit - l.credit), 0) as bigint) as \"Value\" " + JournalFrom + ofAccount
            + " and timezone(co.timezone, e.posted_at) < cast({3} as timestamp)", parameters!).SingleAsync(cancellationToken);

        var totals = await databaseContext.Database.SqlQueryRaw<LedgerTotalsRow>($"""
            select cast(coalesce(sum(l.debit), 0) as bigint) as "TotalDebitAmount",
                   cast(coalesce(sum(l.credit), 0) as bigint) as "TotalCreditAmount",
                   count(*) as "LineCount"
            {JournalFrom}{ofAccount}{inRange}
            """, parameters!).SingleAsync(cancellationToken);

        // The running balance is worked out over every line of the range before the page is cut from it.
        var ledgerRows = databaseContext.Database.SqlQueryRaw<LedgerRow>($$"""
            with moves as (
                select l.entry_date, l.entry_id, l.line_no, e.posted_at, e.source_type, coalesce(l.description, e.description) as description,
                       case when l.customer_id is not null then 'CUSTOMER' when l.vendor_id is not null then 'VENDOR' when l.staff_id is not null then 'STAFF' end as contact_kind,
                       coalesce(l.customer_id, l.vendor_id, l.staff_id) as contact_id, l.debit, l.credit, l.store_id,
                       to_char(timezone(co.timezone, e.posted_at), 'YYYY-MM-DD HH24:MI') as saved_at,
                       sum(l.debit - l.credit) over (order by e.posted_at, l.entry_id, l.line_no) as moved,
                       row_number() over (order by e.posted_at, l.entry_id, l.line_no) as line_order
                {{JournalFrom}}{{ofAccount}}{{inRange}}
            )
            select m.entry_date as "EntryDate", m.entry_id as "EntryId", m.source_type as "SourceTypeCode", m.description as "Description",
                   m.contact_kind as "ContactKindCode", m.contact_id as "ContactId", cast(m.debit as bigint) as "DebitAmount",
                   cast(m.credit as bigint) as "CreditAmount", cast(m.moved as bigint) as "MovedAmount", m.store_id as "StoreId", s.name as "StoreName",
                   m.saved_at as "SavedAt", m.line_order as "LineOrder"
              from moves m
              join core.stores s on s.company_id = {0} and s.id = m.store_id
            """, parameters!);

        var closingBalance = openingBalance + totals.TotalDebitAmount - totals.TotalCreditAmount;
        var lines = await ledgerRows.ToCursorPageAsync(
            new CursorOrder<LedgerRow>().Ascending(row => row.LineOrder), pageRequest, totals.LineCount,
            row =>
            {
                var runningBalance = openingBalance + row.MovedAmount;
                return new AccountLedgerRowResponse(
                    row.EntryDate, row.EntryId, row.SourceTypeCode, includeDescriptions ? row.Description : null, row.ContactKindCode,
                    row.ContactKindCode == ContactKindCodes.Customer ? row.ContactId : null,
                    row.ContactKindCode == ContactKindCodes.Vendor ? row.ContactId : null,
                    row.ContactKindCode == ContactKindCodes.Staff ? row.ContactId : null,
                    row.DebitAmount, row.CreditAmount, Math.Abs(runningBalance), BalanceSideCodes.SideOf(runningBalance), row.StoreId, row.StoreName, row.SavedAt);
            },
            cancellationToken);
        return new AccountLedgerResponse(
            account, fromDate, toDate, storeId,
            Math.Abs(openingBalance), BalanceSideCodes.SideOf(openingBalance),
            totals.TotalDebitAmount, totals.TotalCreditAmount,
            Math.Abs(closingBalance), BalanceSideCodes.SideOf(closingBalance), lines);
    }

    // One row per account (or vendor, or staff member) and store, so a report over several stores shows where each balance stands.
    public async Task<AccountBalanceReportResponse> GetAccountBalancesAsync(
        DateOnly asOfDate, SavedTimeRange savedRange, Guid? storeId, string accountTypeFilter, string amountTypeFilter, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        await RequireReportPermissionAsync(databaseContext, cancellationToken);
        var companyId = currentUser.CompanyId;
        var before = savedRange.Before;

        List<BalanceRow> balances;
        string? contactKindCode = null;
        if (accountTypeFilter.StartsWith(AccountReportRules.ContactsFilterPrefix, StringComparison.Ordinal))
        {
            contactKindCode = accountTypeFilter[AccountReportRules.ContactsFilterPrefix.Length..];
            // The table and the column are chosen from fixed names (never from user input), so they are safe to put into the SQL text.
            var (contactTable, ownerColumn, typeTitle) = contactKindCode switch
            {
                ContactKindCodes.Vendor => ("contacts.vendors", "vendor_id", "Vendor"),
                _ => ("contacts.staff", "staff_id", "Staff"),
            };
            balances = await databaseContext.Database.SqlQueryRaw<BalanceRow>("""
                select cast(null as uuid) as "AccountId", p.id as "ContactId", p.code as "Code", p.name as "Title",
                       '__TYPE_TITLE__' as "TypeTitle", cast(sum(l.debit - l.credit) as bigint) as "Balance", l.store_id as "StoreId", s.name as "StoreName"
                  from __CONTACT_TABLE__ p
                  join acct.journal_lines l on l.company_id = p.company_id and l.__OWNER_COLUMN__ = p.id
                  join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id and e.entry_date = l.entry_date
                  join platform.companies co on co.id = l.company_id
                  join core.stores s on s.company_id = l.company_id and s.id = l.store_id
                 where p.company_id = {0} and not p.is_deleted
                   and timezone(co.timezone, e.posted_at) < cast({1} as timestamp)
                   and (cast({2} as uuid) is null or l.store_id = cast({2} as uuid))
                 group by p.id, p.code, p.name, l.store_id, s.name
                having sum(l.debit - l.credit) <> 0
                 order by p.name, s.name
                """.Replace("__TYPE_TITLE__", typeTitle).Replace("__CONTACT_TABLE__", contactTable).Replace("__OWNER_COLUMN__", ownerColumn),
                companyId, before!, (object?)storeId ?? DBNull.Value).ToListAsync(cancellationToken);
        }
        else
        {
            var mainTypeCode = accountTypeFilter.StartsWith(AccountReportRules.MainTypeFilterPrefix, StringComparison.Ordinal)
                ? accountTypeFilter[AccountReportRules.MainTypeFilterPrefix.Length..] : null;
            var groupCode = accountTypeFilter.StartsWith(AccountReportRules.GroupFilterPrefix, StringComparison.Ordinal)
                ? accountTypeFilter[AccountReportRules.GroupFilterPrefix.Length..] : null;
            balances = await databaseContext.Database.SqlQuery<BalanceRow>($"""
                select a.id as "AccountId", cast(null as uuid) as "ContactId", a.code as "Code", a.name as "Title",
                       coalesce(g.name, 'Group ' || a.group_code) as "TypeTitle", cast(sum(l.debit - l.credit) as bigint) as "Balance",
                       l.store_id as "StoreId", s.name as "StoreName"
                  from acct.journal_lines l
                  join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id and e.entry_date = l.entry_date
                  join platform.companies co on co.id = l.company_id
                  join acct.accounts a on a.company_id = l.company_id and a.id = l.account_id
                  join core.stores s on s.company_id = l.company_id and s.id = l.store_id
                  left join acct.account_groups g on g.company_id = a.company_id and g.group_code = a.group_code
                 where l.company_id = {companyId}
                   and timezone(co.timezone, e.posted_at) < cast({before} as timestamp)
                   and (cast({storeId} as uuid) is null or l.store_id = cast({storeId} as uuid))
                   and ({mainTypeCode}::text is null or a.main_type = {mainTypeCode})
                   and ({groupCode}::text is null or a.group_code = {groupCode})
                 group by a.id, a.code, a.name, a.group_code, g.name, l.store_id, s.name
                having sum(l.debit - l.credit) <> 0
                 order by a.code, s.name
                """).ToListAsync(cancellationToken);
        }

        var shown = balances.Where(row => amountTypeFilter switch
        {
            BalanceSideCodes.Debit => row.Balance > 0,
            BalanceSideCodes.Credit => row.Balance < 0,
            _ => true,
        }).ToList();
        var rows = shown.Select(row => new AccountBalanceRowResponse(
            row.AccountId, null, contactKindCode == ContactKindCodes.Vendor ? row.ContactId : null,
            contactKindCode == ContactKindCodes.Staff ? row.ContactId : null, row.Code, row.Title, row.TypeTitle, Math.Max(row.Balance, 0), Math.Max(-row.Balance, 0),
            row.StoreId, row.StoreName)).ToList();
        return new AccountBalanceReportResponse(asOfDate, storeId, accountTypeFilter, amountTypeFilter, rows,
                                                rows.Sum(row => row.DebitAmount), rows.Sum(row => row.CreditAmount));
    }

    public async Task<TrialBalanceResponse> GetTrialBalanceAsync(
        DateOnly asOfDate, SavedTimeRange savedRange, Guid? storeId, bool includeZeroBalances, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        await RequireReportPermissionAsync(databaseContext, cancellationToken);
        var companyId = currentUser.CompanyId;
        var before = savedRange.Before;

        // Every account with what was moved on it in each store; an account nothing was posted to stands under its own store with zeros.
        var accountRows = await databaseContext.Database.SqlQuery<TrialBalanceAccountRow>($"""
            with moved as (
                select l.account_id, l.store_id, sum(l.debit) as debit, sum(l.credit) as credit
                  from acct.journal_lines l
                  join acct.journal_entries e on e.company_id = l.company_id and e.id = l.entry_id and e.entry_date = l.entry_date
                  join platform.companies co on co.id = l.company_id
                 where l.company_id = {companyId} and timezone(co.timezone, e.posted_at) < cast({before} as timestamp)
                 group by l.account_id, l.store_id
            )
            select a.main_type as "MainTypeCode", a.group_code as "GroupCode", coalesce(g.name, 'Group ' || a.group_code) as "GroupTitle",
                   cast(coalesce(m.debit, 0) as bigint) as "TotalDebit", cast(coalesce(m.credit, 0) as bigint) as "TotalCredit",
                   s.id as "StoreId", s.name as "StoreName"
              from acct.accounts a
              left join moved m on m.account_id = a.id
              join core.stores s on s.company_id = a.company_id and s.id = coalesce(m.store_id, a.store_id)
              left join acct.account_groups g on g.company_id = a.company_id and g.group_code = a.group_code
             where a.company_id = {companyId} and (cast({storeId} as uuid) is null or s.id = cast({storeId} as uuid))
             order by a.group_code, s.name, a.code
            """).ToListAsync(cancellationToken);

        // A head is listed when one of its accounts is: with zero balances left out, an account nothing was ever posted to does not count.
        var rows = accountRows
            .Where(row => includeZeroBalances || row.TotalDebit + row.TotalCredit != 0)
            .GroupBy(row => (row.GroupCode, row.GroupTitle, row.MainTypeCode, row.StoreId, row.StoreName))
            .Select(group => ToTrialBalanceRow(group.Key.GroupCode, group.Key.GroupTitle, group.Key.MainTypeCode,
                                               group.Sum(row => row.TotalDebit), group.Sum(row => row.TotalCredit), group.Key.StoreId, group.Key.StoreName))
            .ToList();

        var totalDebit = rows.Sum(row => row.TotalDebitAmount);
        var totalCredit = rows.Sum(row => row.TotalCreditAmount);
        return new TrialBalanceResponse(asOfDate, storeId, rows, totalDebit, totalCredit,
                                        rows.Sum(row => row.BalanceDebitAmount), rows.Sum(row => row.BalanceCreditAmount),
                                        totalDebit == totalCredit);
    }

    public async Task<GeneralJournalResponse> GetGeneralJournalAsync(
        DateOnly fromDate, DateOnly toDate, SavedTimeRange savedRange, Guid? storeId, string? typeCode, PageRequest pageRequest,
        CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        await RequireReportPermissionAsync(databaseContext, cancellationToken);
        object?[] selectionParameters = [currentUser.CompanyId, savedRange.From, savedRange.Before, storeId, typeCode];
        const string typeFilter = "where (cast({4} as text) is null or journal.type_code = cast({4} as text))";

        var totals = await databaseContext.Database.SqlQueryRaw<JournalTotalsRow>($"""
            {GeneralJournalSelection}
            select cast(coalesce(sum(journal.debit), 0) as bigint) as "TotalDebitAmount",
                   cast(coalesce(sum(journal.credit), 0) as bigint) as "TotalCreditAmount",
                   count(*) as "LineCount"
              from journal {typeFilter}
            """, selectionParameters!).SingleAsync(cancellationToken);

        var journalRows = databaseContext.Database.SqlQueryRaw<JournalRow>($$"""
            {{GeneralJournalSelection}}
            select journal.entry_id as "EntryId", journal.entry_date as "EntryDate", journal.line_no as "LineNumber",
                   journal.store_id as "StoreId", journal.store_name as "StoreName", journal.account_code as "AccountCode",
                   journal.account_name as "AccountTitle", journal.contact_name as "ContactName", journal.type_code as "TypeCode",
                   journal.voucher_no as "VoucherNumber", journal.description as "Description",
                   cast(journal.debit as bigint) as "DebitAmount", cast(journal.credit as bigint) as "CreditAmount", journal.saved_at as "SavedAt",
                   row_number() over (order by journal.posted_at, journal.entry_id, journal.line_no) as "LineOrder"
              from journal {{typeFilter}}
            """, selectionParameters!);

        var lines = await journalRows.ToCursorPageAsync(
            new CursorOrder<JournalRow>().Ascending(row => row.LineOrder), pageRequest, totals.LineCount,
            row => new GeneralJournalRowResponse(
                row.EntryId, row.EntryDate, row.LineNumber, row.StoreId, row.StoreName, row.AccountCode, row.AccountTitle, row.ContactName,
                row.TypeCode, row.VoucherNumber, row.Description, row.DebitAmount, row.CreditAmount, row.SavedAt),
            cancellationToken);
        return new GeneralJournalResponse(fromDate, toDate, storeId, typeCode, totals.TotalDebitAmount, totals.TotalCreditAmount, lines);
    }

    private Task RequireReportPermissionAsync(ApplicationDatabaseContext databaseContext, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId;
        var userId = currentUser.UserId;
        return databaseContext.Database.ExecuteSqlAsync($"select sec.require_permission({companyId}, {userId}, {AccountPermissionCode})", cancellationToken);
    }

    private static AccountLookupItemResponse ToLookupItem(AccountRow row) =>
        new(row.AccountId, row.Code, row.Title, row.MainTypeCode, row.GroupCode, row.GroupTitle, row.StoreId, row.StoreName);

    private static TrialBalanceRowResponse ToTrialBalanceRow(
        string groupCode, string groupTitle, string mainTypeCode, long totalDebit, long totalCredit, Guid storeId, string storeName)
    {
        var netBalance = totalDebit - totalCredit;
        return new TrialBalanceRowResponse(groupCode, groupTitle, mainTypeCode, totalDebit, totalCredit, Math.Max(netBalance, 0), Math.Max(-netBalance, 0),
                                           storeId, storeName);
    }

    private sealed class AccountRow
    {
        public Guid AccountId { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public string MainTypeCode { get; set; } = "";
        public string GroupCode { get; set; } = "";
        public string GroupTitle { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
    }

    private sealed class LedgerTotalsRow
    {
        public long TotalDebitAmount { get; set; }
        public long TotalCreditAmount { get; set; }
        public long LineCount { get; set; }
    }

    private sealed class LedgerRow
    {
        public long LineOrder { get; set; }
        public DateOnly EntryDate { get; set; }
        public Guid EntryId { get; set; }
        public string SourceTypeCode { get; set; } = "";
        public string? Description { get; set; }
        public string? ContactKindCode { get; set; }
        public Guid? ContactId { get; set; }
        public long DebitAmount { get; set; }
        public long CreditAmount { get; set; }
        public long MovedAmount { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string SavedAt { get; set; } = "";
    }

    private sealed class BalanceRow
    {
        public Guid? AccountId { get; set; }
        public Guid? ContactId { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public string TypeTitle { get; set; } = "";
        public long Balance { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
    }

    private sealed class TrialBalanceAccountRow
    {
        public string MainTypeCode { get; set; } = "";
        public string GroupCode { get; set; } = "";
        public string GroupTitle { get; set; } = "";
        public long TotalDebit { get; set; }
        public long TotalCredit { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
    }

    private sealed class JournalTotalsRow
    {
        public long TotalDebitAmount { get; set; }
        public long TotalCreditAmount { get; set; }
        public long LineCount { get; set; }
    }

    private sealed class JournalRow
    {
        public long LineOrder { get; set; }
        public Guid EntryId { get; set; }
        public DateOnly EntryDate { get; set; }
        public int LineNumber { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string AccountCode { get; set; } = "";
        public string AccountTitle { get; set; } = "";
        public string? ContactName { get; set; }
        public string TypeCode { get; set; } = "";
        public long? VoucherNumber { get; set; }
        public string? Description { get; set; }
        public long DebitAmount { get; set; }
        public long CreditAmount { get; set; }
        public string SavedAt { get; set; } = "";
    }
}
