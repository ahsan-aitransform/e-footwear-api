namespace EFootwear.BLL.Purchases.Contracts;

/// <summary>One size going back to the vendor. The value is the store's average cost at the moment of posting, so it is not asked for.</summary>
public sealed record PurchaseReturnLineRequest(Guid VariantId, decimal Quantity);

/// <summary>Purchase Return: pieces of one store go back to one vendor. The client transaction id makes a repeated send harmless: the same document comes back.</summary>
public sealed record CreatePurchaseReturnRequest(
    Guid StoreId,
    Guid VendorId,
    DateOnly ReturnDate,
    Guid ClientTransactionId,
    string? VendorReference,
    string? Note,
    IReadOnlyList<PurchaseReturnLineRequest> Lines);

public sealed record PurchaseReturnLineResponse(
    int LineNumber,
    Guid VariantId,
    string Barcode,
    string ProductName,
    string SizeCode,
    decimal Quantity,
    long UnitCostAmount,
    long AmountAmount);

public sealed record PurchaseReturnResponse(
    Guid Id,
    Guid StoreId,
    string StoreName,
    Guid VendorId,
    string VendorName,
    long DocumentNumber,
    DateOnly ReturnDate,
    string StatusCode,
    string? VendorReference,
    string? Note,
    decimal TotalQuantity,
    long TotalAmount,
    IReadOnlyList<PurchaseReturnLineResponse> Lines);

public sealed record PurchaseReturnReportFilter(Guid? StoreId, Guid? VendorId, DateOnly FromDate, DateOnly ToDate,
    Guid? CategoryId = null, Guid? BrandId = null, Guid? SeasonId = null, Guid? GenderId = null);

/// <summary>One returned size on one return document: what went back to which vendor, from which store, on which day, and what it was worth.</summary>
public sealed record PurchaseReturnReportRowResponse(
    Guid DocumentId,
    long DocumentNumber,
    DateOnly ReturnDate,
    Guid StoreId,
    string StoreName,
    Guid VendorId,
    string VendorName,
    string? VendorReference,
    string ProductCode,
    string ProductName,
    string SizeCode,
    decimal Quantity,
    long UnitCostAmount,
    long AmountAmount);

/// <summary><c>IsTruncated</c> is true when more rows matched than the list holds; the rows are newest first.</summary>
public sealed record PurchaseReturnReportResponse(bool IsTruncated, IReadOnlyList<PurchaseReturnReportRowResponse> Rows);
