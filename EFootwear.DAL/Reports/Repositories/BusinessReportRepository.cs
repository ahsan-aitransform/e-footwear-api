using EFootwear.Domain.Inventory;
using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Abstractions;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.DAL.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Reports.Repositories;

/// <summary>
/// The Sales Report and Stock Position. Posted sale and return documents are added with their own signs (a return is negative), so net
/// figures are plain sums. The time asked is read on the company's clock; row-level security limits the rows to the caller's stores. The parts of the SQL that
/// differ by what the reader chose are fixed texts picked by a switch, never taken from the request.
/// </summary>
public sealed class BusinessReportRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IBusinessReportRepository
{
    private const int TopGroupCount = 10;

    // A sale line records its category, gender, season and salesman, but no vendor: that is the vendor of its product.
    private const string SalesLinesCte = """
        with
        lines as (
            select il.invoice_id, il.store_id, il.doc_type, il.product_id, il.category_id, il.gender_id, il.season_id, il.qty, il.list_price,
                   il.discount_amount, il.net_amount, il.cost_amount, coalesce(il.salesman_staff_id, i.salesman_staff_id) as salesman_id,
                   i.invoice_no, i.salesman_staff_id as bill_salesman_id, timezone(co.timezone, i.occurred_at) as occurred_at,
                   p.name as product_name, p.code as product_code, p.vendor_id
              from sales.invoice_lines il
              join sales.invoices i on i.company_id = il.company_id and i.id = il.invoice_id and i.sale_date = il.sale_date
              join platform.companies co on co.id = il.company_id
              join catalog.products p on p.company_id = il.company_id and p.id = il.product_id
             where il.company_id = {0} and i.status = 'POSTED'
               and (cast({1} as timestamp) is null or timezone(co.timezone, i.occurred_at) >= cast({1} as timestamp))
               and (cast({2} as timestamp) is null or timezone(co.timezone, i.occurred_at) < cast({2} as timestamp))
               and (cast({3} as uuid) is null or il.store_id = cast({3} as uuid))
               and (cast({4} as text) is null or p.name ilike cast({4} as text) or p.code ilike cast({4} as text))
               and (cast({5} as uuid) is null or p.vendor_id = cast({5} as uuid))
               and (cast({6} as uuid) is null or il.category_id = cast({6} as uuid))
               and (cast({7} as uuid) is null or il.gender_id = cast({7} as uuid))
               and (cast({8} as uuid) is null or il.season_id = cast({8} as uuid))
               and (cast({9} as uuid) is null or coalesce(il.salesman_staff_id, i.salesman_staff_id) = cast({9} as uuid))
               and (cast({10} as uuid) is null or p.brand_id = cast({10} as uuid))
        )

        """;

    private object[] SalesParameters(SavedTimeRange savedRange, SalesReportFilter filter, params object[] more)
    {
        var product = string.IsNullOrWhiteSpace(filter.Product)
            ? null
            : "%" + filter.Product.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        object?[] values =
        [
            currentUser.CompanyId, savedRange.From, savedRange.Before, filter.StoreId, product, filter.VendorId, filter.CategoryId, filter.GenderId,
            filter.SeasonId, filter.SalesmanStaffId, filter.BrandId, .. more,
        ];
        return values.Select(value => value ?? DBNull.Value).ToArray();
    }

    public async Task<IReadOnlyList<SalesSummaryRowResponse>> GetSalesSummaryAsync(
        SavedTimeRange savedRange, SalesReportFilter filter, string groupByCode, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var unit = groupByCode switch { "WEEK" => "week", "MONTH" => "month", _ => "day" };
        var sql = SalesLinesCte + """
            select cast(date_trunc('__UNIT__', l.occurred_at) as date) as "PeriodStart", l.store_id as "StoreId", s.name as "StoreName",
                   count(distinct l.invoice_id) filter (where l.doc_type = 'SALE') as "InvoiceCount",
                   cast(coalesce(round(sum(l.list_price * l.qty) filter (where l.doc_type = 'SALE')), 0) as bigint) as "GrossAmount",
                   cast(coalesce(sum(l.discount_amount) filter (where l.doc_type = 'SALE'), 0) as bigint) as "DiscountAmount",
                   cast(coalesce(-sum(l.net_amount) filter (where l.doc_type = 'RETURN'), 0) as bigint) as "ReturnAmount",
                   cast(coalesce(sum(l.net_amount), 0) as bigint) as "NetSalesAmount",
                   cast(coalesce(sum(l.cost_amount), 0) as bigint) as "CostAmount"
              from lines l
              join core.stores s on s.company_id = {0} and s.id = l.store_id
             group by 1, l.store_id, s.name
             order by 1, s.name
            """.Replace("__UNIT__", unit);
        var rows = await databaseContext.Database.SqlQueryRaw<SalesSummaryRow>(sql, SalesParameters(savedRange, filter)).ToListAsync(cancellationToken);
        return rows.Select(row => new SalesSummaryRowResponse(
            row.PeriodStart, row.StoreId, row.StoreName, row.InvoiceCount, row.GrossAmount, row.DiscountAmount, row.ReturnAmount, row.NetSalesAmount, row.CostAmount)).ToList();
    }

    public async Task<SalesByGroupResponse> GetSalesByGroupAsync(
        SavedTimeRange savedRange, SalesReportFilter filter, string dimensionCode, int rowLimit, CancellationToken cancellationToken, bool isTopByQuantity = false)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        // The group is one of a fixed few: its key, name, code and the table that names it are fixed texts.
        var (key, name, code, join) = dimensionCode switch
        {
            "VENDOR" => ("l.vendor_id", "coalesce(g.name, 'No vendor')", "coalesce(g.code, '')", "left join contacts.vendors g on g.company_id = {0} and g.id = l.vendor_id"),
            "CATEGORY" => ("l.category_id", "coalesce(g.name, 'No category')", "''", "left join master.categories g on g.company_id = {0} and g.id = l.category_id"),
            "GENDER" => ("l.gender_id", "coalesce(g.name, 'No gender')", "''", "left join master.genders g on g.company_id = {0} and g.id = l.gender_id"),
            "SEASON" => ("l.season_id", "coalesce(g.name, 'No season')", "''", "left join master.seasons g on g.company_id = {0} and g.id = l.season_id"),
            "SALESMAN" => ("l.salesman_id", "coalesce(g.name, 'No salesman')", "coalesce(g.code, '')", "left join contacts.staff g on g.company_id = {0} and g.id = l.salesman_id"),
            _ => ("l.product_id", "l.product_name", "l.product_code", ""),
        };
        string Fill(string text) => SalesLinesCte + text.Replace("__KEY__", key).Replace("__NAME__", name).Replace("__CODE__", code).Replace("__JOIN__", join);

        var rows = await databaseContext.Database.SqlQueryRaw<GroupSalesRow>(Fill("""
            select coalesce(cast(__KEY__ as text), '') as "GroupKey", __NAME__ as "GroupName", __CODE__ as "GroupCode", l.store_id as "StoreId", s.name as "StoreName",
                   cast(coalesce(sum(l.qty) filter (where l.doc_type = 'SALE'), 0) as numeric) as "QuantitySold",
                   cast(coalesce(-sum(l.qty) filter (where l.doc_type = 'RETURN'), 0) as numeric) as "QuantityReturned",
                   cast(coalesce(sum(l.net_amount), 0) as bigint) as "NetSalesAmount",
                   cast(coalesce(sum(l.cost_amount), 0) as bigint) as "CostAmount"
              from lines l
              join core.stores s on s.company_id = {0} and s.id = l.store_id
              __JOIN__
             group by 1, 2, 3, l.store_id, s.name
             order by sum(l.net_amount) desc, 2, s.name
             limit {11}
            """), SalesParameters(savedRange, filter, rowLimit + 1)).ToListAsync(cancellationToken);

        var topRows = await databaseContext.Database.SqlQueryRaw<TopGroupRow>(Fill("""
            select coalesce(cast(__KEY__ as text), '') as "GroupKey", __NAME__ as "GroupName", cast(coalesce(sum(l.qty), 0) as numeric) as "NetQuantity",
                   cast(coalesce(sum(l.net_amount), 0) as bigint) as "NetSalesAmount", cast(coalesce(sum(l.cost_amount), 0) as bigint) as "CostAmount"
              from lines l
              __JOIN__
             group by 1, 2
             order by __TOP_ORDER__ desc, 2
             limit {11}
            """).Replace("__TOP_ORDER__", isTopByQuantity ? "sum(l.qty)" : "sum(l.net_amount)"), SalesParameters(savedRange, filter, TopGroupCount)).ToListAsync(cancellationToken);

        return new SalesByGroupResponse(
            dimensionCode,
            rows.Count > rowLimit,
            rows.Take(rowLimit).Select(row => new SalesByGroupRowResponse(
                row.GroupKey, row.GroupName, row.GroupCode, row.StoreId, row.StoreName, row.QuantitySold, row.QuantityReturned, row.NetSalesAmount, row.CostAmount)).ToList(),
            topRows.Select(row => new SalesByGroupTopResponse(row.GroupKey, row.GroupName, row.NetQuantity, row.NetSalesAmount, row.CostAmount)).ToList());
    }

    public async Task<SalesInvoiceReportResponse> GetSalesInvoicesAsync(
        SavedTimeRange savedRange, SalesReportFilter filter, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var rows = await databaseContext.Database.SqlQueryRaw<InvoiceSalesRow>(SalesLinesCte + """
            select l.invoice_id as "InvoiceId", cast(l.invoice_no as text) as "InvoiceNo", l.doc_type as "DocType", l.occurred_at as "OccurredAt",
                   l.store_id as "StoreId", s.name as "StoreName", m.name as "SalesmanName", cast(sum(l.qty) as numeric) as "Quantity",
                   cast(coalesce(sum(l.discount_amount), 0) as bigint) as "DiscountAmount",
                   cast(coalesce(sum(l.net_amount), 0) as bigint) as "NetSalesAmount",
                   cast(coalesce(sum(l.cost_amount), 0) as bigint) as "CostAmount"
              from lines l
              join core.stores s on s.company_id = {0} and s.id = l.store_id
              left join contacts.staff m on m.company_id = {0} and m.id = l.bill_salesman_id
             group by l.invoice_id, l.invoice_no, l.doc_type, l.occurred_at, l.store_id, s.name, m.name
             order by l.occurred_at desc, l.invoice_id
             limit {11}
            """, SalesParameters(savedRange, filter, rowLimit + 1)).ToListAsync(cancellationToken);

        return new SalesInvoiceReportResponse(rows.Count > rowLimit, rows.Take(rowLimit).Select(row => new SalesInvoiceReportRowResponse(
            row.InvoiceId, row.InvoiceNo, row.DocType, row.OccurredAt, row.StoreId, row.StoreName, row.SalesmanName, row.Quantity,
            row.DiscountAmount, row.NetSalesAmount, row.CostAmount)).ToList());
    }

    public async Task<SalesFilterOptionsResponse> GetSalesFilterOptionsAsync(CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);

        // The table name is one of the fixed texts below.
        async Task<IReadOnlyList<SalesFilterOptionResponse>> ListAsync(string table)
        {
            var rows = await databaseContext.Database.SqlQueryRaw<OptionRow>(
                """select id as "Id", name as "Name" from __TABLE__ where company_id = {0} order by name""".Replace("__TABLE__", table),
                currentUser.CompanyId).ToListAsync(cancellationToken);
            return rows.Select(row => new SalesFilterOptionResponse(row.Id, row.Name)).ToList();
        }

        // Salesmen are the staff of the caller's own stores; the other lists belong to the whole company.
        var salesmen = await databaseContext.Database.SqlQuery<OptionRow>($"""
            select id as "Id", name as "Name" from contacts.staff
             where company_id = {currentUser.CompanyId} and core.store_allowed(current_store_id) order by name
            """).ToListAsync(cancellationToken);

        return new SalesFilterOptionsResponse(
            await ListAsync("contacts.vendors"), await ListAsync("master.categories"), await ListAsync("master.genders"),
            await ListAsync("master.seasons"), salesmen.Select(row => new SalesFilterOptionResponse(row.Id, row.Name)).ToList());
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
            // one row per product, colour and size (a variant) in each store
            "DETAIL" => ("cast(v.id as text)", "p.name", "left join master.colors g on g.company_id = v.company_id and g.id = v.color_id"),
            _ => ("cast(s.id as text)", "s.name", ""),
        };
        var isDetail = filter.GroupByCode == "DETAIL";
        var sql = """
            select __KEY__ as "GroupKey", __NAME__ as "GroupName", s.id as "StoreId", s.name as "StoreName",
                   cast(coalesce(sum(b.qty_on_hand), 0) as numeric) as "PieceCount",
                   cast(coalesce(round(sum(b.qty_on_hand * b.avg_cost)), 0) as bigint) as "CostValueAmount",
                   cast(coalesce(round(sum(b.qty_on_hand * coalesce(o.sale_price, vp.sale_price, 0))), 0) as bigint) as "SaleValueAmount",
                   __COLOR__ as "ColorName", __SIZE__ as "SizeCode", __BARCODE__ as "Barcode"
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
             group by __KEY__, __NAME__, s.id, s.name__DETAILGROUP__
             order by __NAME____DETAILORDER__, s.name
             limit {6}
            """.Replace("__COLOR__", isDetail ? "g.name" : "cast(null as text)").Replace("__SIZE__", isDetail ? "v.size_code" : "cast(null as text)")
            .Replace("__BARCODE__", isDetail ? "v.barcode" : "cast(null as text)")
            .Replace("__DETAILGROUP__", isDetail ? ", g.name, v.size_code, v.barcode" : "")
            .Replace("__DETAILORDER__", isDetail ? ", g.name, length(v.size_code), v.size_code, cast(v.id as text)" : "")
            .Replace("__KEY__", key).Replace("__NAME__", name).Replace("__JOIN__", join);

        var rows = await databaseContext.Database.SqlQueryRaw<StockRow>(sql,
            currentUser.CompanyId, (object?)filter.StoreId ?? DBNull.Value, (object?)filter.CategoryId ?? DBNull.Value, (object?)filter.BrandId ?? DBNull.Value,
            (object?)filter.SeasonId ?? DBNull.Value, (object?)filter.GenderId ?? DBNull.Value, rowLimit + 1).ToListAsync(cancellationToken);

        var isTruncated = rows.Count > rowLimit;
        var items = rows.Take(rowLimit).Select(row => new StockPositionRowResponse(
            row.GroupKey, row.GroupName, row.StoreId, row.StoreName, row.PieceCount, row.CostValueAmount, row.SaleValueAmount, row.ColorName, row.SizeCode, row.Barcode)).ToList();
        return new StockPositionResponse(filter.GroupByCode, filter.StoreId, isTruncated, items);
    }

    public async Task<StockAuditReportResponse> GetStockAuditAsync(
        SavedTimeRange savedRange, Guid? storeId, string? statusCode, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var from = savedRange.From;
        var before = savedRange.Before;
        var auditType = InventoryDocumentTypeCodes.Audit;
        var draft = InventoryDocumentStatusCodes.Draft;
        var pending = InventoryDocumentStatusCodes.PendingApproval;
        var posted = InventoryDocumentStatusCodes.Posted;
        var fetchLimit = rowLimit + 1;

        // The sizes of an audit are the scanned ones and the ones it posted; while it waits for approval with the non-scanned items, also the sizes in stock.
        var rows = await databaseContext.Database.SqlQuery<StockAuditRow>($"""
            with audits as (
                select d.company_id, d.id, d.store_id, d.doc_no, d.doc_date, d.status, d.reason, d.created_by, d.created_at, d.posted_by, d.posted_at, co.timezone,
                       (d.status = {pending} and coalesce((select a.includes_unscanned_items from inv.stock_audit_approval_events a
                                                            where a.company_id = d.company_id and a.document_id = d.id
                                                            order by a.created_at desc, a.id desc limit 1), false)) as with_unscanned
                  from inv.documents d
                  join platform.companies co on co.id = d.company_id
                 where d.company_id = {companyId} and d.doc_type = {auditType} and not d.is_deleted and d.status in ({draft}, {pending}, {posted})
                   and (cast({storeId} as uuid) is null or d.store_id = cast({storeId} as uuid))
                   and (cast({statusCode} as text) is null or d.status::text = cast({statusCode} as text))
                   and (cast({from} as timestamp) is null or timezone(co.timezone, d.created_at) >= cast({from} as timestamp))
                   and (cast({before} as timestamp) is null or timezone(co.timezone, d.created_at) < cast({before} as timestamp))
            ), scanned as (
                select s.document_id, s.variant_id, sum(s.quantity) as quantity
                  from inv.stock_audit_scans s join audits a on a.company_id = s.company_id and a.id = s.document_id
                 group by s.document_id, s.variant_id
            ), candidates as (
                select document_id, variant_id from scanned
                union
                select l.document_id, l.variant_id from inv.document_lines l join audits a on a.company_id = l.company_id and a.id = l.document_id
                union
                select a.id, b.variant_id from audits a
                  join inv.stock_balances b on b.company_id = a.company_id and b.store_id = a.store_id and b.qty_on_hand > 0
                 where a.with_unscanned
            )
            select a.id as "AuditId", a.doc_no as "DocumentNumber", a.doc_date as "AuditDate", a.status as "StatusCode", a.store_id as "StoreId", s.name as "StoreName",
                   a.reason as "Note", starter.full_name as "StartedByName", to_char(timezone(a.timezone, a.created_at), 'YYYY-MM-DD HH24:MI') as "StartedAt",
                   poster.full_name as "PostedByName", to_char(timezone(a.timezone, a.posted_at), 'YYYY-MM-DD HH24:MI') as "PostedAt",
                   va.id as "VariantId", va.barcode as "Barcode", pr.code as "ProductCode", pr.name as "ProductName", cat.name as "CategoryName",
                   br.name as "BrandName", ge.name as "GenderName", se.name as "SeasonName", cl.name as "ColorName", va.size_code as "SizeCode",
                   cast(case when a.status = {posted} then coalesce(dl.expected_qty, sc.quantity, 0) else coalesce(sb.qty_on_hand, 0) end as numeric) as "ExpectedQuantity",
                   cast(coalesce(sc.quantity, 0) as numeric) as "CountedQuantity",
                   cast(vp.purchase_price as bigint) as "PurchasePriceAmount", cast(vp.sale_price as bigint) as "SalePriceAmount",
                   (sc.variant_id is not null) as "WasScanned"
              from candidates c
              join audits a on a.id = c.document_id
              join core.stores s on s.company_id = a.company_id and s.id = a.store_id
              join catalog.variants va on va.company_id = a.company_id and va.id = c.variant_id
              join catalog.products pr on pr.company_id = va.company_id and pr.id = va.product_id
              join catalog.variant_prices vp on vp.company_id = va.company_id and vp.variant_id = va.id
              left join master.categories cat on cat.company_id = pr.company_id and cat.id = pr.category_id
              left join master.brands br on br.company_id = pr.company_id and br.id = pr.brand_id
              left join master.genders ge on ge.company_id = pr.company_id and ge.id = pr.gender_id
              left join master.seasons se on se.company_id = pr.company_id and se.id = pr.season_id
              left join master.colors cl on cl.company_id = va.company_id and cl.id = va.color_id
              left join scanned sc on sc.document_id = c.document_id and sc.variant_id = c.variant_id
              left join inv.stock_balances sb on sb.company_id = a.company_id and sb.store_id = a.store_id and sb.variant_id = c.variant_id
              left join inv.document_lines dl on dl.company_id = a.company_id and dl.document_id = a.id and dl.variant_id = c.variant_id
              left join sec.users starter on starter.company_id = a.company_id and starter.id = a.created_by
              left join sec.users poster on poster.company_id = a.company_id and poster.id = a.posted_by
             order by a.doc_date desc, a.doc_no desc, a.id, pr.name, va.size_code, va.id
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        static long Value(decimal quantity, long price) => (long)Math.Round(quantity * price, MidpointRounding.AwayFromZero);
        var items = rows.Take(rowLimit).Select(row =>
        {
            var difference = row.CountedQuantity - row.ExpectedQuantity;
            return new StockAuditReportRowResponse(row.AuditId, row.DocumentNumber, row.AuditDate, row.StatusCode, row.StoreId, row.StoreName, row.Note,
                row.StartedByName, row.StartedAt, row.PostedByName, row.PostedAt, row.VariantId, row.Barcode, row.ProductCode, row.ProductName, row.CategoryName,
                row.BrandName, row.GenderName, row.SeasonName, row.ColorName, row.SizeCode, row.ExpectedQuantity, row.CountedQuantity, difference,
                row.PurchasePriceAmount, row.SalePriceAmount, Value(row.ExpectedQuantity, row.PurchasePriceAmount), Value(row.CountedQuantity, row.PurchasePriceAmount),
                Value(row.CountedQuantity, row.SalePriceAmount), Value(difference, row.PurchasePriceAmount), Value(difference, row.SalePriceAmount), row.WasScanned);
        }).ToList();
        return new StockAuditReportResponse(rows.Count > rowLimit, items);
    }

    private sealed class StockAuditRow
    {
        public Guid AuditId { get; set; }
        public long DocumentNumber { get; set; }
        public DateOnly AuditDate { get; set; }
        public string StatusCode { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string? Note { get; set; }
        public string? StartedByName { get; set; }
        public string StartedAt { get; set; } = "";
        public string? PostedByName { get; set; }
        public string? PostedAt { get; set; }
        public Guid VariantId { get; set; }
        public string Barcode { get; set; } = "";
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string? CategoryName { get; set; }
        public string? BrandName { get; set; }
        public string? GenderName { get; set; }
        public string? SeasonName { get; set; }
        public string? ColorName { get; set; }
        public string SizeCode { get; set; } = "";
        public decimal ExpectedQuantity { get; set; }
        public decimal CountedQuantity { get; set; }
        public long PurchasePriceAmount { get; set; }
        public long SalePriceAmount { get; set; }
        public bool WasScanned { get; set; }
    }

    public async Task<DeadStockResponse> GetDeadStockAsync(SavedTimeRange savedRange, Guid? storeId, decimal minimumQuantitySold, ProductAttributeFilter attributes, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var from = savedRange.From;
        var before = savedRange.Before;
        var fetchLimit = rowLimit + 1;

        // Stock in hand per product and store, the pieces sold in the time chosen (returns count against them), and the last day the product sold in that store.
        var rows = await databaseContext.Database.SqlQuery<DeadStockRow>($"""
            with stock as (
                select v.product_id, b.store_id, sum(b.qty_on_hand) as pieces, round(sum(b.qty_on_hand * b.avg_cost)) as cost_value,
                       round(sum(b.qty_on_hand * coalesce(o.sale_price, vp.sale_price, 0))) as sale_value
                  from inv.stock_balances b
                  join catalog.variants v on v.company_id = b.company_id and v.id = b.variant_id
                  left join catalog.variant_prices vp on vp.company_id = b.company_id and vp.variant_id = b.variant_id
                  left join catalog.store_price_overrides o on o.company_id = b.company_id and o.store_id = b.store_id and o.variant_id = b.variant_id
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
                   cast(so.last_sold_at as date) as "LastSoldOn", cast(st.cost_value as bigint) as "CostValueAmount",
                   cast(st.sale_value as bigint) as "SaleValueAmount"
              from stock st
              join catalog.products p on p.company_id = {companyId} and p.id = st.product_id
              join core.stores s on s.company_id = {companyId} and s.id = st.store_id
              left join sold so on so.product_id = st.product_id and so.store_id = st.store_id
             where coalesce(so.pieces_sold, 0) < {minimumQuantitySold}
               and (cast({attributes.CategoryId} as uuid) is null or p.category_id = cast({attributes.CategoryId} as uuid))
               and (cast({attributes.BrandId} as uuid) is null or p.brand_id = cast({attributes.BrandId} as uuid))
               and (cast({attributes.SeasonId} as uuid) is null or p.season_id = cast({attributes.SeasonId} as uuid))
               and (cast({attributes.GenderId} as uuid) is null or p.gender_id = cast({attributes.GenderId} as uuid))
             order by so.last_sold_at nulls first, st.cost_value desc, p.name, s.name
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        var isTruncated = rows.Count > rowLimit;
        var items = rows.Take(rowLimit).Select(row => new DeadStockRowResponse(
            row.ProductId, row.ProductCode, row.ProductName, row.StoreId, row.StoreName, row.PiecesInStock, row.PiecesSold, row.LastSoldOn, row.CostValueAmount, row.SaleValueAmount)).ToList();
        return new DeadStockResponse(storeId, minimumQuantitySold, isTruncated, items);
    }

    public async Task<CutSizeResponse> GetCutSizeAsync(CutSizeFilter filter, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var storeId = filter.StoreId;
        var categoryId = filter.CategoryId;
        var brandId = filter.BrandId;
        var seasonId = filter.SeasonId;
        var genderId = filter.GenderId;
        var minimumMissing = filter.MinimumMissingSizes;
        var fetchLimit = rowLimit + 1;

        // The size run of an article is the sizes its active variants have. A store is looked at only for the articles it still holds some of.
        var rows = await databaseContext.Database.SqlQuery<CutSizeRow>($"""
            with run as (
                select v.product_id, v.color_id, v.size_group_id, v.size_code, v.id as variant_id
                  from catalog.variants v
                  join catalog.products p on p.company_id = v.company_id and p.id = v.product_id
                 where v.company_id = {companyId} and v.status = 'ACTIVE' and not v.is_deleted and not p.is_deleted
                   and (cast({categoryId} as uuid) is null or p.category_id = cast({categoryId} as uuid))
                   and (cast({brandId} as uuid) is null or p.brand_id = cast({brandId} as uuid))
                   and (cast({seasonId} as uuid) is null or p.season_id = cast({seasonId} as uuid))
                   and (cast({genderId} as uuid) is null or p.gender_id = cast({genderId} as uuid))
            ), held as (
                select distinct r.product_id, r.color_id, b.store_id
                  from run r
                  join inv.stock_balances b on b.company_id = {companyId} and b.variant_id = r.variant_id
                 where b.qty_on_hand > 0
                   and (cast({storeId} as uuid) is null or b.store_id = cast({storeId} as uuid))
            ), sizes as (
                select h.product_id, h.color_id, h.store_id, r.size_code, min(coalesce(z.sort_order, 0)) as sort_order,
                       coalesce(sum(b.qty_on_hand), 0) as qty, coalesce(sum(b.qty_on_hand * b.avg_cost), 0) as cost_value,
                       coalesce(sum(b.qty_on_hand * coalesce(o.sale_price, vp.sale_price, 0)), 0) as sale_value
                  from held h
                  join run r on r.product_id = h.product_id and r.color_id is not distinct from h.color_id
                  left join master.sizes z on z.company_id = {companyId} and z.size_group_id = r.size_group_id and z.size_code = r.size_code
                  left join inv.stock_balances b on b.company_id = {companyId} and b.variant_id = r.variant_id and b.store_id = h.store_id
                  left join catalog.variant_prices vp on vp.company_id = {companyId} and vp.variant_id = r.variant_id
                  left join catalog.store_price_overrides o on o.company_id = {companyId} and o.store_id = h.store_id and o.variant_id = r.variant_id
                 group by h.product_id, h.color_id, h.store_id, r.size_code
            )
            select p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName", c.name as "ColorName", s.id as "StoreId", s.name as "StoreName",
                   string_agg(z.size_code || ' (' || cast(trim_scale(z.qty) as text) || ')', ', ' order by z.sort_order, z.size_code) filter (where z.qty > 0) as "AvailableSizes",
                   string_agg(z.size_code, ', ' order by z.sort_order, z.size_code) filter (where z.qty <= 0) as "MissingSizes",
                   cast(count(*) filter (where z.qty <= 0) as int) as "MissingSizeCount",
                   cast(count(*) as int) as "TotalSizeCount",
                   cast(coalesce(sum(z.qty) filter (where z.qty > 0), 0) as numeric) as "PieceCount",
                   cast(coalesce(round(sum(z.cost_value) filter (where z.qty > 0)), 0) as bigint) as "CostValueAmount",
                   cast(coalesce(round(sum(z.sale_value) filter (where z.qty > 0)), 0) as bigint) as "SaleValueAmount"
              from sizes z
              join catalog.products p on p.company_id = {companyId} and p.id = z.product_id
              join core.stores s on s.company_id = {companyId} and s.id = z.store_id
              left join master.colors c on c.company_id = {companyId} and c.id = z.color_id
             group by p.id, p.code, p.name, z.color_id, c.name, s.id, s.name
            having count(*) filter (where z.qty <= 0) >= {minimumMissing}
             order by count(*) filter (where z.qty <= 0) desc, p.name, c.name, s.name
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        return new CutSizeResponse(storeId, rows.Count > rowLimit, rows.Take(rowLimit).Select(row => new CutSizeRowResponse(
            row.ProductId, row.ProductCode, row.ProductName, row.ColorName, row.StoreId, row.StoreName, row.AvailableSizes ?? "", row.MissingSizes ?? "",
            row.MissingSizeCount, row.TotalSizeCount, row.PieceCount, row.CostValueAmount, row.SaleValueAmount)).ToList());
    }

    public async Task<StockAgingResponse> GetStockAgingAsync(StockAgingFilter filter, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var storeId = filter.StoreId;
        var categoryId = filter.CategoryId;
        var brandId = filter.BrandId;
        var seasonId = filter.SeasonId;
        var genderId = filter.GenderId;
        var asOfDate = filter.AsOfDate;
        var fetchLimit = rowLimit + 1;

        // The stock of a past day is the stock now without what moved after it. The pieces in hand are the newest ones received (oldest leave first). Goods a customer brought back or a voided sale are not new arrivals. Pieces no
        // arrival accounts for are as old as the first movement of that size in the store.
        var rows = await databaseContext.Database.SqlQuery<StockAgingRow>($"""
            with today as (
                select least(cast({asOfDate} as date), cast(timezone(co.timezone, now()) as date)) as day from platform.companies co where co.id = {companyId}
            ), stock as (
                select b.store_id, b.variant_id, v.product_id, v.size_code, h.on_hand, b.avg_cost, coalesce(o.sale_price, vp.sale_price, 0) as sale_price
                  from inv.stock_balances b
                  join catalog.variants v on v.company_id = b.company_id and v.id = b.variant_id
                  join catalog.products p on p.company_id = v.company_id and p.id = v.product_id
                  left join catalog.variant_prices vp on vp.company_id = b.company_id and vp.variant_id = b.variant_id
                  left join catalog.store_price_overrides o on o.company_id = b.company_id and o.store_id = b.store_id and o.variant_id = b.variant_id
                 cross join lateral (
                       select b.qty_on_hand - coalesce(sum(later.qty), 0) as on_hand from inv.stock_ledger later
                        where later.company_id = b.company_id and later.store_id = b.store_id and later.variant_id = b.variant_id
                          and later.txn_date > (select day from today)) h
                 where b.company_id = {companyId} and h.on_hand > 0
                   -- on a chosen day only the sizes that had already moved in that store were there
                   and (cast({asOfDate} as date) is null or exists (select 1 from inv.stock_ledger earlier
                         where earlier.company_id = b.company_id and earlier.store_id = b.store_id and earlier.variant_id = b.variant_id
                           and earlier.txn_date <= (select day from today)))
                   and (cast({storeId} as uuid) is null or b.store_id = cast({storeId} as uuid))
                   and (cast({categoryId} as uuid) is null or p.category_id = cast({categoryId} as uuid))
                   and (cast({brandId} as uuid) is null or p.brand_id = cast({brandId} as uuid))
                   and (cast({seasonId} as uuid) is null or p.season_id = cast({seasonId} as uuid))
                   and (cast({genderId} as uuid) is null or p.gender_id = cast({genderId} as uuid))
            ), arrivals as (
                select l.store_id, l.variant_id, l.txn_date, l.qty,
                       coalesce(sum(l.qty) over (partition by l.store_id, l.variant_id order by l.txn_at desc, l.id desc
                                                 rows between unbounded preceding and 1 preceding), 0) as newer
                  from inv.stock_ledger l
                  join stock s on s.store_id = l.store_id and s.variant_id = l.variant_id
                 where l.company_id = {companyId} and l.qty > 0 and l.txn_date <= (select day from today)
                   and l.doc_type in ('OPENING', 'PURCHASE', 'TRANSFER_IN', 'TRANSFER_FOUND', 'ADJUSTMENT', 'AUDIT')
            ), taken as (
                select s.store_id, s.variant_id, a.txn_date, least(a.qty, s.on_hand - a.newer) as qty
                  from stock s
                  join arrivals a on a.store_id = s.store_id and a.variant_id = s.variant_id and a.newer < s.on_hand
            ), unexplained as (
                select s.store_id, s.variant_id,
                       (select min(l.txn_date) from inv.stock_ledger l
                         where l.company_id = {companyId} and l.store_id = s.store_id and l.variant_id = s.variant_id) as txn_date,
                       s.on_hand - coalesce((select sum(t.qty) from taken t where t.store_id = s.store_id and t.variant_id = s.variant_id), 0) as qty
                  from stock s
            ), aged as (
                select x.store_id, x.variant_id, x.qty, greatest(coalesce((select day from today) - x.txn_date, 9999), 0) as days
                  from (select * from taken union all select * from unexplained where qty > 0) x
            ), sizes as (
                select s.product_id, s.store_id,
                       string_agg(s.size_code || ' (' || trim_scale(s.pieces) || ')', ', ' order by length(s.size_code), s.size_code) as sizes
                  from (select product_id, store_id, size_code, cast(sum(on_hand) as numeric) as pieces from stock group by product_id, store_id, size_code) s
                 group by s.product_id, s.store_id
            )
            select p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName", st.id as "StoreId", st.name as "StoreName",
                   cast(coalesce(sum(a.qty) filter (where a.days <= 30), 0) as numeric) as "PiecesUpTo30",
                   cast(coalesce(sum(a.qty) filter (where a.days between 31 and 60), 0) as numeric) as "Pieces31To60",
                   cast(coalesce(sum(a.qty) filter (where a.days between 61 and 90), 0) as numeric) as "Pieces61To90",
                   cast(coalesce(sum(a.qty) filter (where a.days between 91 and 180), 0) as numeric) as "Pieces91To180",
                   cast(coalesce(sum(a.qty) filter (where a.days > 180), 0) as numeric) as "PiecesOver180",
                   cast(sum(a.qty) as numeric) as "PieceCount",
                   cast(max(a.days) as int) as "OldestDays",
                   cast(round(sum(a.qty * s.avg_cost)) as bigint) as "CostValueAmount",
                   cast(coalesce(round(sum(a.qty * s.avg_cost) filter (where a.days > 90)), 0) as bigint) as "CostValueOver90Amount",
                   cast(round(sum(a.qty * s.sale_price)) as bigint) as "SaleValueAmount",
                   z.sizes as "Sizes"
              from aged a
              join stock s on s.store_id = a.store_id and s.variant_id = a.variant_id
              join catalog.products p on p.company_id = {companyId} and p.id = s.product_id
              join core.stores st on st.company_id = {companyId} and st.id = a.store_id
              join sizes z on z.product_id = p.id and z.store_id = st.id
             group by p.id, p.code, p.name, st.id, st.name, z.sizes
             order by max(a.days) desc, sum(a.qty * s.avg_cost) desc, p.name, st.name
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        return new StockAgingResponse(storeId, rows.Count > rowLimit, rows.Take(rowLimit).Select(row => new StockAgingRowResponse(
            row.ProductId, row.ProductCode, row.ProductName, row.StoreId, row.StoreName, row.PiecesUpTo30, row.Pieces31To60, row.Pieces61To90,
            row.Pieces91To180, row.PiecesOver180, row.PieceCount, row.OldestDays, row.CostValueAmount, row.CostValueOver90Amount, row.Sizes, row.SaleValueAmount)).ToList());
    }

    private sealed class StockAgingRow
    {
        public string Sizes { get; set; } = "";
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal PiecesUpTo30 { get; set; }
        public decimal Pieces31To60 { get; set; }
        public decimal Pieces61To90 { get; set; }
        public decimal Pieces91To180 { get; set; }
        public decimal PiecesOver180 { get; set; }
        public decimal PieceCount { get; set; }
        public int OldestDays { get; set; }
        public long CostValueAmount { get; set; }
        public long CostValueOver90Amount { get; set; }
        public long SaleValueAmount { get; set; }
    }

    private sealed class CutSizeRow
    {
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string? ColorName { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string? AvailableSizes { get; set; }
        public string? MissingSizes { get; set; }
        public int MissingSizeCount { get; set; }
        public int TotalSizeCount { get; set; }
        public decimal PieceCount { get; set; }
        public long CostValueAmount { get; set; }
        public long SaleValueAmount { get; set; }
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
        public long SaleValueAmount { get; set; }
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

    private sealed class GroupSalesRow
    {
        public string GroupKey { get; set; } = "";
        public string GroupName { get; set; } = "";
        public string GroupCode { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal QuantitySold { get; set; }
        public decimal QuantityReturned { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class TopGroupRow
    {
        public string GroupKey { get; set; } = "";
        public string GroupName { get; set; } = "";
        public decimal NetQuantity { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class InvoiceSalesRow
    {
        public Guid InvoiceId { get; set; }
        public string InvoiceNo { get; set; } = "";
        public string DocType { get; set; } = "";
        public DateTime OccurredAt { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string? SalesmanName { get; set; }
        public decimal Quantity { get; set; }
        public long DiscountAmount { get; set; }
        public long NetSalesAmount { get; set; }
        public long CostAmount { get; set; }
    }

    private sealed class OptionRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class StockRow
    {
        public string? ColorName { get; set; }
        public string? SizeCode { get; set; }
        public string? Barcode { get; set; }
        public string GroupKey { get; set; } = "";
        public string GroupName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal PieceCount { get; set; }
        public long CostValueAmount { get; set; }
        public long SaleValueAmount { get; set; }
    }
}
