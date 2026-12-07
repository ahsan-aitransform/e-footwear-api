using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Dashboards;
using EFootwear.DAL.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Dashboards;

/// <summary>The few dashboard figures no report already gives.</summary>
public sealed class DashboardRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IDashboardRepository
{
    public async Task<DateOnly> GetTodayAsync(CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        return await databaseContext.Database.SqlQuery<DateOnly>($"""
            select cast(timezone(co.timezone, now()) as date) as "Value" from platform.companies co where co.id = {companyId}
            """).SingleAsync(cancellationToken);
    }

    public async Task<DashboardApprovalsResponse> GetPendingApprovalsAsync(Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var row = await databaseContext.Database.SqlQuery<ApprovalsRow>($"""
            select cast((select count(*) from inv.documents d
                          where d.company_id = {companyId} and d.doc_type = 'AUDIT' and d.status = 'PENDING_APPROVAL' and not d.is_deleted
                            and (cast({storeId} as uuid) is null or d.store_id = cast({storeId} as uuid))) as int) as "StockAuditCount",
                   cast((select count(*) from inv.claims c
                          where c.company_id = {companyId} and c.status = 'REQUESTED'
                            and (cast({storeId} as uuid) is null or c.store_id = cast({storeId} as uuid))) as int) as "ClaimCount"
            """).SingleAsync(cancellationToken);
        return new DashboardApprovalsResponse(row.StockAuditCount, row.ClaimCount);
    }

    public async Task<DashboardUnpaidSalaryResponse> GetUnpaidSalaryAsync(Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        // A draft or cancelled salary sheet is not owed yet.
        var row = await databaseContext.Database.SqlQuery<UnpaidRow>($"""
            select cast(coalesce(sum(l.outstanding_amount), 0) as bigint) as "Amount", cast(count(distinct l.staff_id) as int) as "StaffCount"
              from hr.payroll_lines l
             where l.company_id = {companyId} and l.status not in ('DRAFT', 'CANCELLED') and l.outstanding_amount > 0
               and (cast({storeId} as uuid) is null or l.store_id = cast({storeId} as uuid))
            """).SingleAsync(cancellationToken);
        return new DashboardUnpaidSalaryResponse(row.Amount, row.StaffCount);
    }

    public async Task<DashboardOwnSalesResponse> GetOwnSalesAsync(SavedTimeRange savedRange, Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var userId = currentUser.UserId;
        var from = savedRange.From;
        var before = savedRange.Before;
        // A user linked to a staff member owns the bills that name them as salesman; any other user, the bills they saved.
        var row = await databaseContext.Database.SqlQuery<OwnSalesRow>($"""
            with me as (
                select u.id, u.staff_id from sec.users u where u.company_id = {companyId} and u.id = {userId}
            ), bills as (
                select i.id, i.doc_type, i.sale_date
                  from sales.invoices i
                  join platform.companies co on co.id = i.company_id
                 cross join me
                 where i.company_id = {companyId} and i.status = 'POSTED'
                   and timezone(co.timezone, i.occurred_at) >= cast({from} as timestamp) and timezone(co.timezone, i.occurred_at) < cast({before} as timestamp)
                   and (cast({storeId} as uuid) is null or i.store_id = cast({storeId} as uuid))
                   and case when me.staff_id is null then i.created_by = me.id else i.salesman_staff_id = me.staff_id end
            )
            select cast((select count(*) from bills where doc_type = 'SALE') as bigint) as "BillCount",
                   cast(coalesce((select sum(l.qty) from bills b
                                    join sales.invoice_lines l on l.company_id = {companyId} and l.invoice_id = b.id and l.sale_date = b.sale_date), 0) as numeric) as "PieceCount",
                   (select case when me.staff_id is null then null else
                               cast(coalesce((select sum(e.commission_amount) from hr.commission_entries e
                                               join platform.companies co on co.id = e.company_id
                                               where e.company_id = {companyId} and e.staff_id = me.staff_id and e.status <> 'CANCELLED'
                                                 and timezone(co.timezone, e.created_at) >= cast({from} as timestamp) and timezone(co.timezone, e.created_at) < cast({before} as timestamp)
                                                 and (cast({storeId} as uuid) is null or e.store_id = cast({storeId} as uuid))), 0) as bigint) end
                      from me) as "CommissionAmount"
            """).SingleAsync(cancellationToken);
        return new DashboardOwnSalesResponse(row.BillCount, row.PieceCount, row.CommissionAmount);
    }

    private sealed class ApprovalsRow
    {
        public int StockAuditCount { get; set; }
        public int ClaimCount { get; set; }
    }

    private sealed class UnpaidRow
    {
        public long Amount { get; set; }
        public int StaffCount { get; set; }
    }

    private sealed class OwnSalesRow
    {
        public long BillCount { get; set; }
        public decimal PieceCount { get; set; }
        public long? CommissionAmount { get; set; }
    }
}
