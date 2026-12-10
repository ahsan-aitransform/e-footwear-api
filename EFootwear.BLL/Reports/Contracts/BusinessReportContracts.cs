namespace EFootwear.BLL.Reports.Contracts;

/// <summary>One period of the Sales Summary in one store. Returns are the sale value taken back (a positive amount); profit and margin are worked out by the screen.</summary>
public sealed record SalesSummaryRowResponse(
    DateOnly PeriodStart,
    Guid StoreId,
    string StoreName,
    long InvoiceCount,
    long GrossAmount,
    long DiscountAmount,
    long ReturnAmount,
    long NetSalesAmount,
    long CostAmount);

public sealed record SalesSummaryResponse(string GroupByCode, Guid? StoreId, IReadOnlyList<SalesSummaryRowResponse> Rows);

/// <summary>What the Sales Report is narrowed by; every part is optional. A salesman is the one named on the line, or else on the bill.</summary>
public sealed record SalesReportFilter(
    Guid? StoreId, string? Product, Guid? VendorId, Guid? CategoryId, Guid? GenderId, Guid? SeasonId, Guid? SalesmanStaffId, Guid? BrandId = null);

/// <summary>One group (a product, vendor, category, gender, season or salesman) in one store. Net sales are what was sold less what came back; cost follows the same signs.</summary>
public sealed record SalesByGroupRowResponse(
    string GroupKey,
    string GroupName,
    string GroupCode,
    Guid StoreId,
    string StoreName,
    decimal QuantitySold,
    decimal QuantityReturned,
    long NetSalesAmount,
    long CostAmount);

/// <summary>A group with its figures added over every store asked for, for the ranked chart.</summary>
public sealed record SalesByGroupTopResponse(string GroupKey, string GroupName, decimal NetQuantity, long NetSalesAmount, long CostAmount);

/// <summary><c>IsTruncated</c> is true when there are more rows than the list holds; the list is ordered by net sales, highest first.</summary>
public sealed record SalesByGroupResponse(
    string DimensionCode,
    bool IsTruncated,
    IReadOnlyList<SalesByGroupRowResponse> Rows,
    IReadOnlyList<SalesByGroupTopResponse> TopGroups);

/// <summary>One posted bill. With filters, its figures are those of the lines that match. A return has negative pieces and amounts.</summary>
public sealed record SalesInvoiceReportRowResponse(
    Guid InvoiceId,
    string InvoiceNo,
    string DocType,
    DateTime OccurredAt,
    Guid StoreId,
    string StoreName,
    string? SalesmanName,
    decimal Quantity,
    long DiscountAmount,
    long NetSalesAmount,
    long CostAmount);

public sealed record SalesInvoiceReportResponse(bool IsTruncated, IReadOnlyList<SalesInvoiceReportRowResponse> Rows);

public sealed record SalesFilterOptionResponse(Guid Id, string Name);

/// <summary>The lists the Sales Report filters choose from, so that its readers need no permission on the master data screens.</summary>
public sealed record SalesFilterOptionsResponse(
    IReadOnlyList<SalesFilterOptionResponse> Vendors,
    IReadOnlyList<SalesFilterOptionResponse> Categories,
    IReadOnlyList<SalesFilterOptionResponse> Genders,
    IReadOnlyList<SalesFilterOptionResponse> Seasons,
    IReadOnlyList<SalesFilterOptionResponse> Salesmen);

/// <summary>Stock of one group (a store, category, brand, season, gender or product) in one store, with its worth at cost and at the sale price.</summary>
public sealed record StockPositionRowResponse(
    string GroupKey,
    string GroupName,
    Guid StoreId,
    string StoreName,
    decimal PieceCount,
    long CostValueAmount,
    long SaleValueAmount,
    string? ColorName = null,
    string? SizeCode = null,
    string? Barcode = null);

public sealed record StockPositionResponse(string GroupByCode, Guid? StoreId, bool IsTruncated, IReadOnlyList<StockPositionRowResponse> Rows);

public sealed record StockPositionFilter(Guid? StoreId, Guid? CategoryId, Guid? BrandId, Guid? SeasonId, Guid? GenderId, string GroupByCode);

/// <summary>Stock in hand of a product in one store that sold fewer pieces than asked in the time chosen. <c>LastSoldOn</c> is the last day the product sold in that store at all (empty if never).</summary>
public sealed record DeadStockRowResponse(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    Guid StoreId,
    string StoreName,
    decimal PiecesInStock,
    decimal PiecesSold,
    DateOnly? LastSoldOn,
    long CostValueAmount,
    long SaleValueAmount);

public sealed record DeadStockResponse(Guid? StoreId, decimal MinimumQuantitySold, bool IsTruncated, IReadOnlyList<DeadStockRowResponse> Rows);

/// <summary>An article (a product in one colour) a store holds with a broken size run. <c>AvailableSizes</c> reads "40 (2), 41 (1)"; <c>MissingSizes</c> reads "39, 42".</summary>
public sealed record CutSizeRowResponse(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string? ColorName,
    Guid StoreId,
    string StoreName,
    string AvailableSizes,
    string MissingSizes,
    int MissingSizeCount,
    int TotalSizeCount,
    decimal PieceCount,
    long CostValueAmount,
    long SaleValueAmount);

public sealed record CutSizeResponse(Guid? StoreId, bool IsTruncated, IReadOnlyList<CutSizeRowResponse> Rows);

public sealed record CutSizeFilter(Guid? StoreId, Guid? CategoryId, Guid? BrandId, Guid? SeasonId, Guid? GenderId, int MinimumMissingSizes);

/// <summary>The pieces of a product one store holds, split by how many days ago they arrived there, assuming the oldest pieces leave first.</summary>
public sealed record StockAgingRowResponse(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    Guid StoreId,
    string StoreName,
    decimal PiecesUpTo30,
    decimal Pieces31To60,
    decimal Pieces61To90,
    decimal Pieces91To180,
    decimal PiecesOver180,
    decimal PieceCount,
    int OldestDays,
    long CostValueAmount,
    long CostValueOver90Amount,
    string Sizes,
    long SaleValueAmount);

public sealed record StockAgingResponse(Guid? StoreId, bool IsTruncated, IReadOnlyList<StockAgingRowResponse> Rows);

/// <summary>AsOfDate: the stock and its age at the end of that day; today when empty or later than today.</summary>
public sealed record StockAgingFilter(Guid? StoreId, Guid? CategoryId, Guid? BrandId, Guid? SeasonId, Guid? GenderId, DateOnly? AsOfDate = null);

/// <summary>
/// One size of one stock audit, with everything the report shows. The book quantity is the stock now until the audit is posted, then the quantity the posting
/// used. The values use the article's present purchase and sale price, as the audit screen does.
/// </summary>
public sealed record StockAuditReportRowResponse(
    Guid AuditId,
    long DocumentNumber,
    DateOnly AuditDate,
    string StatusCode,
    Guid StoreId,
    string StoreName,
    string? Note,
    string? StartedByName,
    string StartedAt,
    string? PostedByName,
    string? PostedAt,
    Guid VariantId,
    string Barcode,
    string ProductCode,
    string ProductName,
    string? CategoryName,
    string? BrandName,
    string? GenderName,
    string? SeasonName,
    string? ColorName,
    string SizeCode,
    decimal ExpectedQuantity,
    decimal CountedQuantity,
    decimal DifferenceQuantity,
    long PurchasePriceAmount,
    long SalePriceAmount,
    long ExpectedPurchaseValueAmount,
    long CountedPurchaseValueAmount,
    long CountedSaleValueAmount,
    long DifferencePurchaseValueAmount,
    long DifferenceSaleValueAmount,
    bool WasScanned);

public sealed record StockAuditReportResponse(bool IsTruncated, IReadOnlyList<StockAuditReportRowResponse> Rows);
