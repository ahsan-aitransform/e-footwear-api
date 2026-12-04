using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Commissions.Abstractions;
using EFootwear.BLL.Commissions.Contracts;
using EFootwear.BLL.Common;
using EFootwear.DAL.Persistence;
using EFootwear.DAL.Common;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Commissions.Repositories;

/// <summary>
/// The commission entries: listing and totals. Entries are never inserted, changed or deleted from here. The tables are isolated by company and store; the
/// queries also name the caller's stores.
/// </summary>
public sealed class CommissionEntryRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : ICommissionEntryRepository
{
    private static readonly SortableFields<CommissionEntrySql.EntryRow> SortableEntryFields = new SortableFields<CommissionEntrySql.EntryRow>()
        .Allow("saleDate", row => row.SaleDate)
        .Allow("staffName", row => row.StaffName)
        .Allow("invoiceNumber", row => row.InvoiceNumber)
        .Allow("commissionAmount", row => row.CommissionAmount)
        .Allow("baseAmount", row => row.BaseAmount)
        .Allow("statusCode", row => row.StatusCode);

    public async Task<PagedResult<CommissionEntryResponse>> SearchAsync(CommissionEntrySearchRequest filter, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var filterParameters = BuildFilterParameters(filter, pageRequest.SearchText is null ? null : EFootwear.DAL.Common.LikePattern.Contains(pageRequest.SearchText));

        var totalCount = await databaseContext.Database
            .SqlQueryRaw<long>($"select count(*) as \"Value\" from (select 1 {CommissionEntrySql.FromAndWhere} {CommissionEntrySql.InvoiceGroupBy}) grouped", filterParameters)
            .SingleAsync(cancellationToken);
        if (totalCount == 0) return PagedResult<CommissionEntryResponse>.Empty(pageRequest);

        var order = SortableEntryFields.Requested(pageRequest, out _)
            .Descending(row => row.SaleDate).Descending(row => row.InvoiceNumber).Ascending(row => row.StaffName).Ascending(row => row.Id);

        return await databaseContext.Database
            .SqlQueryRaw<CommissionEntrySql.EntryRow>($"select {CommissionEntrySql.InvoiceColumns} {CommissionEntrySql.FromAndWhere} {CommissionEntrySql.InvoiceGroupBy}", filterParameters)
            .ToCursorPageAsync(order, pageRequest, totalCount, CommissionEntrySql.ToResponse, cancellationToken);
    }

    public async Task<CommissionEntryTotalsResponse> GetTotalsAsync(CommissionEntrySearchRequest filter, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var totals = await databaseContext.Database.SqlQueryRaw<TotalsRow>($$"""
            select cast(coalesce(sum(e.commission_amount) filter (where e.status = 'PENDING'), 0) as bigint) as "PendingAmount",
                   cast(coalesce(sum(e.commission_amount) filter (where e.status in ('APPROVED', 'ON_HOLD')), 0) as bigint) as "ApprovedAmount",
                   cast(coalesce(sum(e.commission_amount) filter (where e.status = 'PAID'), 0) as bigint) as "PaidAmount",
                   cast(coalesce(sum(e.commission_amount), 0) as bigint) as "TotalAmount",
                   count(distinct (e.invoice_id, e.staff_id, e.entry_type, e.status, e.sale_date, l.period_month)) as "EntryCount"
            {{CommissionEntrySql.FromAndWhere}}
            """, BuildFilterParameters(filter, null)).SingleAsync(cancellationToken);
        var saleAmount = await databaseContext.Database.SqlQueryRaw<long>($$"""
            select cast(coalesce(sum(line.base_amount), 0) as bigint) as "Value"
              from (select max(e.base_amount) as base_amount {{CommissionEntrySql.FromAndWhere}} group by e.invoice_line_id, e.entry_type) line
            """, BuildFilterParameters(filter, null)).SingleAsync(cancellationToken);
        return new CommissionEntryTotalsResponse(totals.PendingAmount, totals.ApprovedAmount, totals.PaidAmount, totals.TotalAmount, totals.EntryCount, saleAmount);
    }

    private object?[] BuildFilterParameters(CommissionEntrySearchRequest filter, string? searchPattern) =>
    [
        currentUser.CompanyId, filter.StoreId, filter.StaffId, filter.StatusCode, filter.FromDate, filter.ToDate,
        currentUser.HasAccessToAllStores, currentUser.AssignedStoreIds.ToArray(), searchPattern,
    ];

    private sealed class TotalsRow
    {
        public long PendingAmount { get; set; }
        public long ApprovedAmount { get; set; }
        public long PaidAmount { get; set; }
        public long TotalAmount { get; set; }
        public long EntryCount { get; set; }
    }
}
