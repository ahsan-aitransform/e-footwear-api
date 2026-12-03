using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Abstractions;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.Domain.Common;

namespace EFootwear.BLL.Reports.Services;

/// <summary>
/// Sales Summary, Sales by Product and Stock Position. Read-only. This service checks the filters and the store scope; row-level security limits
/// the data to the caller's stores, and an owner may leave the store empty to see every store ("All Stores").
/// </summary>
public sealed class BusinessReportService(IBusinessReportRepository reportRepository, ICurrentUser currentUser)
{
    public const string GroupByDay = "DAY";
    public const string GroupByWeek = "WEEK";
    public const string GroupByMonth = "MONTH";

    public static readonly IReadOnlyList<string> StockGroupCodes = ["STORE", "CATEGORY", "BRAND", "SEASON", "GENDER", "PRODUCT"];

    private const int ProductRowLimit = 5000;
    private const int StockRowLimit = 5000;

    public async Task<SalesSummaryResponse> GetSalesSummaryAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, Guid? storeId, string? groupBy, CancellationToken cancellationToken)
    {
        var groupByCode = string.IsNullOrWhiteSpace(groupBy) ? GroupByDay : groupBy.Trim().ToUpperInvariant();
        if (groupByCode is not (GroupByDay or GroupByWeek or GroupByMonth))
            throw new DomainException(ErrorKind.Validation, "Group the sales by day, week or month.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(storeId);
        var rows = await reportRepository.GetSalesSummaryAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), storeId, groupByCode, cancellationToken);
        return new SalesSummaryResponse(groupByCode, storeId, rows);
    }

    public Task<SalesByProductResponse> GetSalesByProductAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, Guid? storeId, CancellationToken cancellationToken)
    {
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(storeId);
        return reportRepository.GetSalesByProductAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), storeId, ProductRowLimit, cancellationToken);
    }

    public Task<StockPositionResponse> GetStockPositionAsync(StockPositionFilter filter, CancellationToken cancellationToken)
    {
        var groupByCode = string.IsNullOrWhiteSpace(filter.GroupByCode) ? "STORE" : filter.GroupByCode.Trim().ToUpperInvariant();
        if (!StockGroupCodes.Contains(groupByCode))
            throw new DomainException(ErrorKind.Validation, "Group the stock by store, category, brand, season, gender or product.");
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetStockPositionAsync(filter with { GroupByCode = groupByCode }, StockRowLimit, cancellationToken);
    }

    /// <summary>Dead Stock: products still in stock that sold fewer pieces than <paramref name="minimumQuantitySold"/> (1 = not sold at all) in the time chosen.</summary>
    public Task<DeadStockResponse> GetDeadStockAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, Guid? storeId, decimal? minimumQuantitySold, CancellationToken cancellationToken)
    {
        var minimum = minimumQuantitySold ?? 1m;
        if (minimum <= 0 || minimum > 1_000_000m)
            throw new DomainException(ErrorKind.Validation, "Enter a minimum quantity sold of 1 or more.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(storeId);
        return reportRepository.GetDeadStockAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), storeId, minimum, StockRowLimit, cancellationToken);
    }

    private static void EnsureDateRange(DateOnly fromDate, DateOnly toDate)
    {
        if (fromDate > toDate)
            throw new DomainException(ErrorKind.Validation, "The To date cannot be before the From date.");
    }

    private void EnsureStoreScope(Guid? storeId)
    {
        if (storeId is { } id && !currentUser.CanAccessStore(id))
            throw new DomainException(ErrorKind.Forbidden, "You do not have access to this store.");
    }
}
