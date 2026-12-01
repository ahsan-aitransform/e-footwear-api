using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Commissions.Abstractions;
using EFootwear.BLL.Commissions.Contracts;
using EFootwear.BLL.Common;
using EFootwear.DAL.Persistence;
using EFootwear.DAL.Common;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Commissions.Repositories;

/// <summary>
/// The commission entries: listing, totals and approval. Approval calls hr.approve_commissions, which checks the COMMISSION_APPROVE permission again inside
/// the database. Entries are never inserted, changed or deleted from here. The tables are isolated by company and store; the queries also name the caller's stores.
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
            .SqlQueryRaw<long>($"select count(*) as \"Value\" {CommissionEntrySql.FromAndWhere}", filterParameters)
            .SingleAsync(cancellationToken);
        if (totalCount == 0) return PagedResult<CommissionEntryResponse>.Empty(pageRequest);

        var order = SortableEntryFields.Requested(pageRequest, out _)
            .Descending(row => row.SaleDate).Descending(row => row.InvoiceNumber).Ascending(row => row.StaffName).Ascending(row => row.Id);

        return await databaseContext.Database
            .SqlQueryRaw<CommissionEntrySql.EntryRow>($"select {CommissionEntrySql.Columns} {CommissionEntrySql.FromAndWhere}", filterParameters)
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
                   count(*) as "EntryCount"
            {{CommissionEntrySql.FromAndWhere}}
            """, BuildFilterParameters(filter, null)).SingleAsync(cancellationToken);
        return new CommissionEntryTotalsResponse(totals.PendingAmount, totals.ApprovedAmount, totals.PaidAmount, totals.TotalAmount, totals.EntryCount);
    }

    public async Task<int> ApproveAsync(Guid storeId, DateOnly fromDate, DateOnly toDate, Guid userId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        return await databaseContext.Database.SqlQuery<int>($"""
            select hr.approve_commissions({companyId}, {storeId}, {fromDate}, {toDate}, {userId}) as "Value"
            """).SingleAsync(cancellationToken);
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
