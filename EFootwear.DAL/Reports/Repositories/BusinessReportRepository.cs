using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Abstractions;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.DAL.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Reports.Repositories;

/// <summary>
/// Sales Summary, Sales by Product and Stock Position. Posted sale and return documents are added with their own signs (a return is negative), so net
/// figures are plain sums. The time asked is read on the company's clock; row-level security limits the rows to the caller's stores. The parts of the SQL that
/// differ by what the reader chose are fixed texts picked by a switch, never taken from the request.
/// </summary>
public sealed class BusinessReportRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IBusinessReportRepository
{
    private const int TopProductCount = 10;

    public async Task<IReadOnlyList<SalesSummaryRowResponse>> GetSalesSummaryAsync(
        SavedTimeRange savedRange, Guid? storeId, string groupByCode, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var unit = groupByCode switch { "WEEK" => "week", "MONTH" => "month", _ => "day" };
        var from = savedRange.From;
        var before = savedRange.Before;

        var rows = await databaseContext.Database.SqlQuery<SalesSummaryRow>($"""
            select cast(date_trunc({unit}::text, timezone(co.timezone, i.occurred_at)) as date) as "PeriodStart", i.store_id as "StoreId", s.name as "StoreName",
                   count(*) filter (where i.doc_type = 'SALE') as "InvoiceCount",
                   cast(coalesce(sum(i.gross_amount) filter (where i.doc_type = 'SALE'), 0) as bigint) as "GrossAmount",
                   cast(coalesce(sum(i.line_discount_amount + i.bill_discount_amount) filter (where i.doc_type = 'SALE'), 0) as bigint) as "DiscountAmount",
                   cast(coalesce(-sum(i.net_amount) filter (where i.doc_type = 'RETURN'), 0) as bigint) as "ReturnAmount",
                   cast(coalesce(sum(i.net_amount), 0) as bigint) as "NetSalesAmount",
                   cast(coalesce(sum(i.cost_amount), 0) as bigint) as "CostAmount"
              from sales.invoices i
              join platform.companies co on co.id = i.company_id
              join core.stores s on s.company_id = i.company_id and s.id = i.store_id
             where i.company_id = {companyId} and i.status = 'POSTED'
               and (cast({from} as timestamp) is null or timezone(co.timezone, i.occurred_at) >= cast({from} as timestamp))
               and (cast({before} as timestamp) is null or timezone(co.timezone, i.occurred_at) < cast({before} as timestamp))
               and (cast({storeId} as uuid) is null or i.store_id = cast({storeId} as uuid))
             group by 1, i.store_id, s.name
             order by 1, s.name
            """).ToListAsync(cancellationToken);
        return rows.Select(row => new SalesSummaryRowResponse(
            row.PeriodStart, row.StoreId, row.StoreName, row.InvoiceCount, row.GrossAmount, row.DiscountAmount, row.ReturnAmount, row.NetSalesAmount, row.CostAmount)).ToList();
    }

    public async Task<SalesByProductResponse> GetSalesByProductAsync(SavedTimeRange savedRange, Guid? storeId, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var from = savedRange.From;
        var before = savedRange.Before;
        var fetchLimit = rowLimit + 1;

        var rows = await databaseContext.Database.SqlQuery<ProductSalesRow>($"""
            select p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName", il.store_id as "StoreId", s.name as "StoreName",
                   cast(coalesce(sum(il.qty) filter (where il.doc_type = 'SALE'), 0) as numeric) as "QuantitySold",
                   cast(coalesce(-sum(il.qty) filter (where il.doc_type = 'RETURN'), 0) as numeric) as "QuantityReturned",
                   cast(coalesce(sum(il.net_amount), 0) as bigint) as "NetSalesAmount",
                   cast(coalesce(sum(il.cost_amount), 0) as bigint) as "CostAmount"
              from sales.invoice_lines il
              join sales.invoices i on i.company_id = il.company_id and i.id = il.invoice_id and i.sale_date = il.sale_date
              join platform.companies co on co.id = il.company_id
              join catalog.products p on p.company_id = il.company_id and p.id = il.product_id
              join core.stores s on s.company_id = il.company_id and s.id = il.store_id
             where il.company_id = {companyId} and i.status = 'POSTED'
               and (cast({from} as timestamp) is null or timezone(co.timezone, i.occurred_at) >= cast({from} as timestamp))
               and (cast({before} as timestamp) is null or timezone(co.timezone, i.occurred_at) < cast({before} as timestamp))
               and (cast({storeId} as uuid) is null or il.store_id = cast({storeId} as uuid))
             group by p.id, p.code, p.name, il.store_id, s.name
             order by sum(il.net_amount) desc, p.name, s.name
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        var topRows = await databaseContext.Database.SqlQuery<TopProductRow>($"""
            select p.id as "ProductId", p.name as "ProductName", cast(coalesce(sum(il.qty), 0) as numeric) as "NetQuantity",
                   cast(coalesce(sum(il.net_amount), 0) as bigint) as "NetSalesAmount", cast(coalesce(sum(il.cost_amount), 0) as bigint) as "CostAmount"
              from sales.invoice_lines il
              join sales.invoices i on i.company_id = il.company_id and i.id = il.invoice_id and i.sale_date = il.sale_date
              join platform.companies co on co.id = il.company_id
              join catalog.products p on p.company_id = il.company_id and p.id = il.product_id
             where il.company_id = {companyId} and i.status = 'POSTED'
               and (cast({from} as timestamp) is null or timezone(co.timezone, i.occurred_at) >= cast({from} as timestamp))
               and (cast({before} as timestamp) is null or timezone(co.timezone, i.occurred_at) < cast({before} as timestamp))
               and (cast({storeId} as uuid) is null or il.store_id = cast({storeId} as uuid))
             group by p.id, p.name
             order by sum(il.net_amount) desc, p.name
             limit {TopProductCount}
            """).ToListAsync(cancellationToken);

        var isTruncated = rows.Count > rowLimit;
        var items = rows.Take(rowLimit).Select(row => new SalesByProductRowResponse(
            row.ProductId, row.ProductCode, row.ProductName, row.StoreId, row.StoreName, row.QuantitySold, row.QuantityReturned, row.NetSalesAmount, row.CostAmount)).ToList();
        var top = topRows.Select(row => new SalesByProductTopResponse(row.ProductId, row.ProductName, row.NetQuantity, row.NetSalesAmount, row.CostAmount)).ToList();
        return new SalesByProductResponse(storeId, isTruncated, items, top);
    }

    public async Task<StockPositionResponse> GetStockPositionAsync(StockPositionFilter filter, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        // The group is one of a fixed few: its key, its name and the table that names it are fixed texts.
        var (key, name, join) = filter.GroupByCode switch
        {
            "CATEGORY" => ("coalesce(cast(p.category_id as text), '')", "coalesce(g.name, 'No category')", "left join master.categories g on g.company_id = p.company_id and g.id = p.category_id"),
            "BRAND" => ("coalesce(cast(p.brand_id as text), '')", "coalesce(g.name, 'No brand')", "left join master.brands g on g.company_id = p.company_id and g.id = p.brand_id"),
            "SEASON" => ("coalesce(cast(p.season_id as text), '')", "coalesce(g.name, 'No season')", "left join master.seasons g on g.company_id = p.company_id and g.id = p.season_id"),
            "GENDER" => ("coalesce(cast(p.gender_id as text), '')", "coalesce(g.name, 'No gender')", "left join master.genders g on g.company_id = p.company_id and g.id = p.gender_id"),
            "PRODUCT" => ("cast(p.id as text)", "p.name", ""),
            _ => ("cast(s.id as text)", "s.name", ""),
        };
        var sql = """
            select __KEY__ as "GroupKey", __NAME__ as "GroupName", s.id as "StoreId", s.name as "StoreName",
                   cast(coalesce(sum(b.qty_on_hand), 0) as numeric) as "PieceCount",
                   cast(coalesce(round(sum(b.qty_on_hand * b.avg_cost)), 0) as bigint) as "CostValueAmount",
                   cast(coalesce(round(sum(b.qty_on_hand * coalesce(o.sale_price, vp.sale_price, 0))), 0) as bigint) as "SaleValueAmount"
              from inv.stock_balances b
              join catalog.variants v on v.company_id = b.company_id and v.id = b.variant_id
              join catalog.products p on p.company_id = v.company_id and p.id = v.product_id
              join core.stores s on s.company_id = b.company_id and s.id = b.store_id
              left join catalog.variant_prices vp on vp.company_id = b.company_id and vp.variant_id = b.variant_id
              left join catalog.store_price_overrides o on o.company_id = b.company_id and o.store_id = b.store_id and o.variant_id = b.variant_id
              __JOIN__
             where b.company_id = {0} and b.qty_on_hand <> 0
               and (cast({1} as uuid) is null or b.store_id = cast({1} as uuid))
               and (cast({2} as uuid) is null or p.category_id = cast({2} as uuid))
               and (cast({3} as uuid) is null or p.brand_id = cast({3} as uuid))
               and (cast({4} as uuid) is null or p.season_id = cast({4} as uuid))
               and (cast({5} as uuid) is null or p.gender_id = cast({5} as uuid))
             group by __KEY__, __NAME__, s.id, s.name
             order by __NAME__, s.name
             limit {6}
            """.Replace("__KEY__", key).Replace("__NAME__", name).Replace("__JOIN__", join);

        var rows = await databaseContext.Database.SqlQueryRaw<StockRow>(sql,
            currentUser.CompanyId, (object?)filter.StoreId ?? DBNull.Value, (object?)filter.CategoryId ?? DBNull.Value, (object?)filter.BrandId ?? DBNull.Value,
            (object?)filter.SeasonId ?? DBNull.Value, (object?)filter.GenderId ?? DBNull.Value, rowLimit + 1).ToListAsync(cancellationToken);

        var isTruncated = rows.Count > rowLimit;
        var items = rows.Take(rowLimit).Select(row => new StockPositionRowResponse(
            row.GroupKey, row.GroupName, row.StoreId, row.StoreName, row.PieceCount, row.CostValueAmount, row.SaleValueAmount)).ToList();
        return new StockPositionResponse(filter.GroupByCode, filter.StoreId, isTruncated, items);
    }

    public async Task<DeadStockResponse> GetDeadStockAsync(SavedTimeRange savedRange, Guid? storeId, decimal minimumQuantitySold, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var from = savedRange.From;
        var before = savedRange.Before;
        var fetchLimit = rowLimit + 1;

        // Stock in hand per product and store, the pieces sold in the time chosen (returns count against them), and the last day the product sold in that store.
        var rows = await databaseContext.Database.SqlQuery<DeadStockRow>($"""
            with stock as (
                select v.product_id, b.store_id, sum(b.qty_on_hand) as pieces, round(sum(b.qty_on_hand * b.avg_cost)) as cost_value
                  from inv.stock_balances b
                  join catalog.variants v on v.company_id = b.company_id and v.id = b.variant_id
                 where b.company_id = {companyId} and b.qty_on_hand > 0
                   and (cast({storeId} as uuid) is null or b.store_id = cast({storeId} as uuid))
                 group by v.product_id, b.store_id
            ), sold as (
                select il.product_id, il.store_id,
                       coalesce(sum(il.qty) filter (
                           where (cast({from} as timestamp) is null or timezone(co.timezone, i.occurred_at) >= cast({from} as timestamp))
                             and (cast({before} as timestamp) is null or timezone(co.timezone, i.occurred_at) < cast({before} as timestamp))), 0) as pieces_sold,
                       max(timezone(co.timezone, i.occurred_at)) filter (where il.doc_type = 'SALE') as last_sold_at
                  from sales.invoice_lines il
                  join sales.invoices i on i.company_id = il.company_id and i.id = il.invoice_id and i.sale_date = il.sale_date
                  join platform.companies co on co.id = il.company_id
                 where il.company_id = {companyId} and i.status = 'POSTED'
                   and (cast({storeId} as uuid) is null or il.store_id = cast({storeId} as uuid))
                 group by il.product_id, il.store_id
            )
            select p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName", s.id as "StoreId", s.name as "StoreName",
                   cast(st.pieces as numeric) as "PiecesInStock", cast(coalesce(so.pieces_sold, 0) as numeric) as "PiecesSold",
                   cast(so.last_sold_at as date) as "LastSoldOn", cast(st.cost_value as bigint) as "CostValueAmount"
              from stock st
              join catalog.products p on p.company_id = {companyId} and p.id = st.product_id
              join core.stores s on s.company_id = {companyId} and s.id = st.store_id
              left join sold so on so.product_id = st.product_id and so.store_id = st.store_id
             where coalesce(so.pieces_sold, 0) < {minimumQuantitySold}
             order by so.last_sold_at nulls first, st.cost_value desc, p.name, s.name
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        var isTruncated = rows.Count > rowLimit;
        var items = rows.Take(rowLimit).Select(row => new DeadStockRowResponse(
            row.ProductId, row.ProductCode, row.ProductName, row.StoreId, row.StoreName, row.PiecesInStock, row.PiecesSold, row.LastSoldOn, row.CostValueAmount)).ToList();
        return new DeadStockResponse(storeId, minimumQuantitySold, isTruncated, items);
    }

    private sealed class DeadStockRow
    {
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal PiecesInStock { get; set; }
        public decimal PiecesSold { get; set; }
        public DateOnly? LastSoldOn { get; set; }
        public long CostValueAmount { get; set; }
    }

    private sealed class SalesSummaryRow
    {
        public DateOnly PeriodStart { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public long InvoiceCount { get; set; }
        public long GrossAmount { get; set; }
        public long DiscountAmount { get; set; }
        public long ReturnAmount { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class ProductSalesRow
    {
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal QuantitySold { get; set; }
        public decimal QuantityReturned { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class TopProductRow
    {
        public Guid ProductId { get; set; }
        public string ProductName { get; set; } = "";
        public decimal NetQuantity { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class StockRow
    {
        public string GroupKey { get; set; } = "";
        public string GroupName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal PieceCount { get; set; }
        public long CostValueAmount { get; set; }
        public long SaleValueAmount { get; set; }
    }
}
