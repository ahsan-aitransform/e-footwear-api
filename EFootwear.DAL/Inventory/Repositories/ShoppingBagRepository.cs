using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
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

    public async Task<PagedResult<ShoppingBagMovementResponse>> ListMovementsAsync(Guid? storeId, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var skippedCount = pageRequest.SkippedItemCount;
        var pageSize = pageRequest.PageSize;
        var rows = await databaseContext.Database.SqlQuery<MovementRow>($"""
            select count(*) over() as "TotalCount", m.id as "Id", m.store_id as "StoreId", s.name as "StoreName", m.movement_type as "MovementTypeCode",
                   m.quantity as "Quantity", m.balance_after as "BalanceAfter", i.invoice_no as "InvoiceNumber", m.note as "Note",
                   u.full_name as "CreatedByName", m.created_at as "CreatedAt"
              from inv.shopping_bag_movements m
              join core.stores s on s.company_id = m.company_id and s.id = m.store_id
              left join sales.invoices i on i.company_id = m.company_id and i.id = m.invoice_id
              left join sec.users u on u.company_id = m.company_id and u.id = m.created_by
             where m.company_id = {companyId} and (cast({storeId} as uuid) is null or m.store_id = cast({storeId} as uuid))
             order by m.created_at desc, m.id desc
             offset {skippedCount} limit {pageSize}
            """).ToListAsync(cancellationToken);
        if (rows.Count == 0) return PagedResult<ShoppingBagMovementResponse>.Empty(pageRequest);
        var items = rows.Select(row => new ShoppingBagMovementResponse(row.Id, row.StoreId, row.StoreName, row.MovementTypeCode, row.Quantity,
            row.BalanceAfter, row.InvoiceNumber, row.Note, row.CreatedByName, row.CreatedAt)).ToList();
        return new PagedResult<ShoppingBagMovementResponse>(items, pageRequest.PageNumber, pageRequest.PageSize, rows[0].TotalCount);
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

    private sealed class MovementRow
    {
        public long TotalCount { get; set; }
        public Guid Id { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string MovementTypeCode { get; set; } = "";
        public int Quantity { get; set; }
        public int BalanceAfter { get; set; }
        public long? InvoiceNumber { get; set; }
        public string? Note { get; set; }
        public string? CreatedByName { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }
}
