using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Inventory.Abstractions;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.DAL.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Inventory.Repositories;

/// <summary>The shopping bag tables of migration 1508. The count only ever changes through inv.post_shopping_bag_move.</summary>
public sealed class ShoppingBagRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IShoppingBagRepository
{
    public async Task<IReadOnlyList<ShoppingBagStockResponse>> ListStockAsync(CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var rows = await databaseContext.Database.SqlQuery<StockRow>($"""
            select s.id as "StoreId", s.name as "StoreName", coalesce(b.quantity_on_hand, 0) as "QuantityOnHand"
              from core.stores s
              left join inv.shopping_bag_stock b on b.company_id = s.company_id and b.store_id = s.id
             where s.company_id = {companyId} and s.is_active and s.id <> '00000000-0000-0000-0000-000000000000'::uuid
             order by s.name
            """).ToListAsync(cancellationToken);
        return rows.Select(row => new ShoppingBagStockResponse(row.StoreId, row.StoreName, row.QuantityOnHand)).ToList();
    }

    public async Task<int> GetQuantityOnHandAsync(Guid storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        return await databaseContext.Database.SqlQuery<int>($"""
            select coalesce((select quantity_on_hand from inv.shopping_bag_stock where company_id = {companyId} and store_id = {storeId}), 0) as "Value"
            """).SingleAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ShoppingBagDayResponse>> ListDaysAsync(Guid? storeId, DateOnly fromDate, DateOnly toDate, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        // The first change of a day shows what the store held when the day began (the count after it, less its own quantity); the last shows what was left.
        // A day is a day of the company's clock, and a whole day is always taken, so the first and last of the day are right whatever the dates asked for.
        var rows = await databaseContext.Database.SqlQuery<DayRow>($"""
            with moves as (
                select m.store_id, cast(timezone(co.timezone, m.created_at) as date) as day, m.movement_type, m.quantity, m.balance_after, m.note, m.created_at,
                       row_number() over (partition by m.store_id, cast(timezone(co.timezone, m.created_at) as date) order by m.created_at, m.id) as first_rank,
                       row_number() over (partition by m.store_id, cast(timezone(co.timezone, m.created_at) as date) order by m.created_at desc, m.id desc) as last_rank
                  from inv.shopping_bag_movements m
                  join platform.companies co on co.id = m.company_id
                 where m.company_id = {companyId} and (cast({storeId} as uuid) is null or m.store_id = cast({storeId} as uuid))
                   and cast(timezone(co.timezone, m.created_at) as date) between cast({fromDate} as date) and cast({toDate} as date)
            )
            select moves.store_id as "StoreId", s.name as "StoreName", moves.day as "Day",
                   cast(max(case when moves.first_rank = 1 then moves.balance_after - moves.quantity end) as integer) as "Opening",
                   cast(coalesce(sum(moves.quantity) filter (where moves.movement_type = 'ADDED'), 0) as integer) as "Added",
                   cast(-coalesce(sum(moves.quantity) filter (where moves.movement_type in ('SALE', 'SALE_VOID')), 0) as integer) as "UsedInSales",
                   cast(-coalesce(sum(moves.quantity) filter (where moves.movement_type = 'REMOVED'), 0) as integer) as "Removed",
                   cast(max(case when moves.last_rank = 1 then moves.balance_after end) as integer) as "Remaining",
                   string_agg(moves.note, '; ' order by moves.created_at) filter (where moves.movement_type = 'REMOVED' and moves.note is not null) as "RemovalReasons"
              from moves
              join core.stores s on s.company_id = {companyId} and s.id = moves.store_id
             group by moves.store_id, s.name, moves.day
             order by moves.day desc, s.name
            """).ToListAsync(cancellationToken);
        return rows.Select(row => new ShoppingBagDayResponse(
            row.StoreId, row.StoreName, row.Day, row.Opening, row.Added, row.UsedInSales, row.Removed, row.Remaining, row.RemovalReasons)).ToList();
    }

    public async Task<int> PostMoveAsync(Guid storeId, string movementTypeCode, int signedQuantity, Guid? invoiceId, string? note, Guid? clientTransactionId,
        CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        return await databaseContext.Database.SqlQuery<int>($"""
            select inv.post_shopping_bag_move({companyId}, {storeId}, {movementTypeCode}, {signedQuantity}, cast({invoiceId} as uuid),
                                              cast({note} as text), cast({clientTransactionId} as uuid)) as "Value"
            """).SingleAsync(cancellationToken);
    }

    private sealed class StockRow
    {
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public int QuantityOnHand { get; set; }
    }

    private sealed class DayRow
    {
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public DateOnly Day { get; set; }
        public int Opening { get; set; }
        public int Added { get; set; }
        public int UsedInSales { get; set; }
        public int Removed { get; set; }
        public int Remaining { get; set; }
        public string? RemovalReasons { get; set; }
    }
}
