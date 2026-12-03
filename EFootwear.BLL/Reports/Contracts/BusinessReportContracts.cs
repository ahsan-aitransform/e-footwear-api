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

/// <summary>One product in one store. Net sales are what was sold less what came back; cost follows the same signs.</summary>
public sealed record SalesByProductRowResponse(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    Guid StoreId,
    string StoreName,
    decimal QuantitySold,
    decimal QuantityReturned,
    long NetSalesAmount,
    long CostAmount);

/// <summary>A product with its figures added over every store asked for, for the ranked chart.</summary>
public sealed record SalesByProductTopResponse(Guid ProductId, string ProductName, decimal NetQuantity, long NetSalesAmount, long CostAmount);

/// <summary><c>IsTruncated</c> is true when more products sold than the list holds; the list is ordered by net sales, highest first.</summary>
public sealed record SalesByProductResponse(
    Guid? StoreId,
    bool IsTruncated,
    IReadOnlyList<SalesByProductRowResponse> Rows,
    IReadOnlyList<SalesByProductTopResponse> TopProducts);

/// <summary>Stock of one group (a store, category, brand, season, gender or product) in one store, with its worth at cost and at the sale price.</summary>
public sealed record StockPositionRowResponse(
    string GroupKey,
    string GroupName,
    Guid StoreId,
    string StoreName,
    decimal PieceCount,
    long CostValueAmount,
    long SaleValueAmount);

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
    long CostValueAmount);

public sealed record DeadStockResponse(Guid? StoreId, decimal MinimumQuantitySold, bool IsTruncated, IReadOnlyList<DeadStockRowResponse> Rows);
