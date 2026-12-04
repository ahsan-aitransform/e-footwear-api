using System.Text.Json;
using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Purchases.Abstractions;
using EFootwear.BLL.Purchases.Contracts;
using EFootwear.DAL.Persistence;
using EFootwear.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EFootwear.DAL.Purchases.Repositories;

/// <summary>
/// Purchase Return (migration 1520): one database function posts the return, moves the stock and credits the vendor; the reads list the returns. Row-level
/// security limits every read to the caller's stores. A refusal of a permission inside the function is turned back into a "forbidden" answer with its sentence.
/// </summary>
public sealed class PurchaseReturnRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IPurchaseReturnRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Guid> PostAsync(CreatePurchaseReturnRequest request, string? vendorReference, string? note, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var storeId = request.StoreId;
        var vendorId = request.VendorId;
        var returnDate = request.ReturnDate;
        var clientTransactionId = request.ClientTransactionId;
        var linesJson = JsonSerializer.Serialize(request.Lines.Select(line => new { variantId = line.VariantId, quantity = line.Quantity }), JsonOptions);
        try
        {
            return await databaseContext.Database.SqlQuery<Guid>($"""
                select purch.post_purchase_return({companyId}, {storeId}, {vendorId}, {returnDate}, {clientTransactionId}, {vendorReference}, {note},
                                                  cast({linesJson} as jsonb)) as "Value"
                """).SingleAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege && !exception.MessageText.Contains("row-level security"))
        {
            throw new DomainException(ErrorKind.Forbidden, exception.MessageText);
        }
    }

    public async Task<PurchaseReturnResponse?> FindAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var header = await databaseContext.Database.SqlQuery<HeaderRow>($"""
            select i.id as "Id", i.store_id as "StoreId", s.name as "StoreName", i.vendor_id as "VendorId", v.name as "VendorName", i.invoice_no as "DocumentNumber",
                   i.bill_date as "ReturnDate", i.status as "StatusCode", i.vendor_bill_no as "VendorReference", i.note as "Note"
              from purch.invoices i
              join core.stores s on s.company_id = i.company_id and s.id = i.store_id
              join contacts.vendors v on v.company_id = i.company_id and v.id = i.vendor_id
             where i.company_id = {companyId} and i.id = {documentId} and i.doc_type = 'RETURN'
            """).FirstOrDefaultAsync(cancellationToken);
        if (header is null) return null;

        var lines = await databaseContext.Database.SqlQuery<LineRow>($"""
            select l.line_no as "LineNumber", l.variant_id as "VariantId", va.barcode as "Barcode", p.name as "ProductName", va.size_code as "SizeCode",
                   cast(-l.qty as numeric) as "Quantity", cast(l.unit_cost as bigint) as "UnitCostAmount", cast(-l.line_amount as bigint) as "AmountAmount"
              from purch.invoice_lines l
              join catalog.variants va on va.company_id = l.company_id and va.id = l.variant_id
              join catalog.products p on p.company_id = va.company_id and p.id = va.product_id
             where l.company_id = {companyId} and l.invoice_id = {documentId}
             order by l.line_no
            """).ToListAsync(cancellationToken);
        var items = lines.Select(line => new PurchaseReturnLineResponse(
            line.LineNumber, line.VariantId, line.Barcode, line.ProductName, line.SizeCode, line.Quantity, line.UnitCostAmount, line.AmountAmount)).ToList();
        return new PurchaseReturnResponse(
            header.Id, header.StoreId, header.StoreName, header.VendorId, header.VendorName, header.DocumentNumber, header.ReturnDate, header.StatusCode,
            header.VendorReference, header.Note, items.Sum(line => line.Quantity), items.Sum(line => line.AmountAmount), items);
    }

    public async Task<PurchaseReturnReportResponse> BuildReportAsync(PurchaseReturnReportFilter filter, int rowLimit, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var storeId = filter.StoreId;
        var vendorId = filter.VendorId;
        var fromDate = filter.FromDate;
        var toDate = filter.ToDate;
        var fetchLimit = rowLimit + 1;

        var rows = await databaseContext.Database.SqlQuery<ReportRow>($"""
            select i.id as "DocumentId", i.invoice_no as "DocumentNumber", i.bill_date as "ReturnDate", i.store_id as "StoreId", s.name as "StoreName",
                   i.vendor_id as "VendorId", v.name as "VendorName", i.vendor_bill_no as "VendorReference", p.code as "ProductCode", p.name as "ProductName",
                   va.size_code as "SizeCode", cast(-l.qty as numeric) as "Quantity", cast(l.unit_cost as bigint) as "UnitCostAmount", cast(-l.line_amount as bigint) as "AmountAmount"
              from purch.invoices i
              join purch.invoice_lines l on l.company_id = i.company_id and l.invoice_id = i.id
              join catalog.variants va on va.company_id = l.company_id and va.id = l.variant_id
              join catalog.products p on p.company_id = va.company_id and p.id = va.product_id
              join core.stores s on s.company_id = i.company_id and s.id = i.store_id
              join contacts.vendors v on v.company_id = i.company_id and v.id = i.vendor_id
             where i.company_id = {companyId} and i.doc_type = 'RETURN' and i.status = 'POSTED'
               and i.bill_date >= {fromDate} and i.bill_date <= {toDate}
               and (cast({storeId} as uuid) is null or i.store_id = cast({storeId} as uuid))
               and (cast({vendorId} as uuid) is null or i.vendor_id = cast({vendorId} as uuid))
               and (cast({filter.CategoryId} as uuid) is null or p.category_id = cast({filter.CategoryId} as uuid))
               and (cast({filter.BrandId} as uuid) is null or p.brand_id = cast({filter.BrandId} as uuid))
               and (cast({filter.SeasonId} as uuid) is null or p.season_id = cast({filter.SeasonId} as uuid))
               and (cast({filter.GenderId} as uuid) is null or p.gender_id = cast({filter.GenderId} as uuid))
             order by i.bill_date desc, i.invoice_no desc, l.line_no
             limit {fetchLimit}
            """).ToListAsync(cancellationToken);

        var items = rows.Take(rowLimit).Select(row => new PurchaseReturnReportRowResponse(
            row.DocumentId, row.DocumentNumber, row.ReturnDate, row.StoreId, row.StoreName, row.VendorId, row.VendorName, row.VendorReference,
            row.ProductCode, row.ProductName, row.SizeCode, row.Quantity, row.UnitCostAmount, row.AmountAmount)).ToList();
        return new PurchaseReturnReportResponse(rows.Count > rowLimit, items);
    }

    private sealed class HeaderRow
    {
        public Guid Id { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public Guid VendorId { get; set; }
        public string VendorName { get; set; } = "";
        public long DocumentNumber { get; set; }
        public DateOnly ReturnDate { get; set; }
        public string StatusCode { get; set; } = "";
        public string? VendorReference { get; set; }
        public string? Note { get; set; }
    }

    private sealed class LineRow
    {
        public int LineNumber { get; set; }
        public Guid VariantId { get; set; }
        public string Barcode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string SizeCode { get; set; } = "";
        public decimal Quantity { get; set; }
        public long UnitCostAmount { get; set; }
        public long AmountAmount { get; set; }
    }

    private sealed class ReportRow
    {
        public Guid DocumentId { get; set; }
        public long DocumentNumber { get; set; }
        public DateOnly ReturnDate { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public Guid VendorId { get; set; }
        public string VendorName { get; set; } = "";
        public string? VendorReference { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string SizeCode { get; set; } = "";
        public decimal Quantity { get; set; }
        public long UnitCostAmount { get; set; }
        public long AmountAmount { get; set; }
    }
}
