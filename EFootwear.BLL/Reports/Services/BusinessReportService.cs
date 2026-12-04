using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Abstractions;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.Domain.Common;
using EFootwear.Domain.Inventory;

namespace EFootwear.BLL.Reports.Services;

/// <summary>
/// The Sales Report and Stock Position. Read-only. This service checks the filters and the store scope; row-level security limits
/// the data to the caller's stores, and an owner may leave the store empty to see every store ("All Stores").
/// </summary>
public sealed class BusinessReportService(IBusinessReportRepository reportRepository, ICurrentUser currentUser)
{
    public const string GroupByDay = "DAY";
    public const string GroupByWeek = "WEEK";
    public const string GroupByMonth = "MONTH";

    public static readonly IReadOnlyList<string> StockGroupCodes = ["STORE", "CATEGORY", "BRAND", "SEASON", "GENDER", "PRODUCT", "DETAIL"];

    public static readonly IReadOnlyList<string> SalesDimensionCodes = ["PRODUCT", "VENDOR", "CATEGORY", "GENDER", "SEASON", "SALESMAN"];

    private const int SalesRowLimit = 5000;
    private const int StockRowLimit = 5000;

    public async Task<SalesSummaryResponse> GetSalesSummaryAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, SalesReportFilter filter, string? groupBy, CancellationToken cancellationToken)
    {
        var groupByCode = string.IsNullOrWhiteSpace(groupBy) ? GroupByDay : groupBy.Trim().ToUpperInvariant();
        if (groupByCode is not (GroupByDay or GroupByWeek or GroupByMonth))
            throw new DomainException(ErrorKind.Validation, "Group the sales by day, week or month.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(filter.StoreId);
        var rows = await reportRepository.GetSalesSummaryAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), filter, groupByCode, cancellationToken);
        return new SalesSummaryResponse(groupByCode, filter.StoreId, rows);
    }

    public Task<SalesByGroupResponse> GetSalesByGroupAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, SalesReportFilter filter, string? dimension, CancellationToken cancellationToken)
    {
        var dimensionCode = dimension?.Trim().ToUpperInvariant() ?? "";
        if (!SalesDimensionCodes.Contains(dimensionCode))
            throw new DomainException(ErrorKind.Validation, "Group the sales by product, vendor, category, gender, season or salesman.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetSalesByGroupAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), filter, dimensionCode, SalesRowLimit, cancellationToken);
    }

    public Task<SalesInvoiceReportResponse> GetSalesInvoicesAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, SalesReportFilter filter, CancellationToken cancellationToken)
    {
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetSalesInvoicesAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), filter, SalesRowLimit, cancellationToken);
    }

    public Task<SalesFilterOptionsResponse> GetSalesFilterOptionsAsync(CancellationToken cancellationToken) =>
        reportRepository.GetSalesFilterOptionsAsync(cancellationToken);

    public Task<StockPositionResponse> GetStockPositionAsync(StockPositionFilter filter, CancellationToken cancellationToken)
    {
        var groupByCode = string.IsNullOrWhiteSpace(filter.GroupByCode) ? "STORE" : filter.GroupByCode.Trim().ToUpperInvariant();
        if (!StockGroupCodes.Contains(groupByCode))
            throw new DomainException(ErrorKind.Validation, "Group the stock by store, category, brand, season, gender, product, or product and size.");
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetStockPositionAsync(filter with { GroupByCode = groupByCode }, StockRowLimit, cancellationToken);
    }

    /// <summary>Dead Stock: products still in stock that sold fewer pieces than <paramref name="minimumQuantitySold"/> (1 = not sold at all) in the time chosen.</summary>
    public Task<DeadStockResponse> GetDeadStockAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, Guid? storeId, decimal? minimumQuantitySold, ProductAttributeFilter attributes, CancellationToken cancellationToken)
    {
        var minimum = minimumQuantitySold ?? 1m;
        if (minimum <= 0 || minimum > 1_000_000m)
            throw new DomainException(ErrorKind.Validation, "Enter a minimum quantity sold of 1 or more.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(storeId);
        return reportRepository.GetDeadStockAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), storeId, minimum, attributes, StockRowLimit, cancellationToken);
    }

    public Task<StockAgingResponse> GetStockAgingAsync(StockAgingFilter filter, CancellationToken cancellationToken)
    {
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetStockAgingAsync(filter, StockRowLimit, cancellationToken);
    }

    /// <summary>Stock Audit Report: every size of the audits started in the time chosen. Deleted audits are left out.</summary>
    public Task<StockAuditReportResponse> GetStockAuditAsync(
        DateOnly fromDate, DateOnly toDate, TimeOnly? fromTime, TimeOnly? toTime, Guid? storeId, string? statusCode, CancellationToken cancellationToken)
    {
        var status = string.IsNullOrWhiteSpace(statusCode) ? null : statusCode.Trim().ToUpperInvariant();
        if (status is not (null or InventoryDocumentStatusCodes.Draft or InventoryDocumentStatusCodes.PendingApproval or InventoryDocumentStatusCodes.Posted))
            throw new DomainException(ErrorKind.Validation, "Choose audits that are being counted, waiting for approval or posted.");
        EnsureDateRange(fromDate, toDate);
        EnsureStoreScope(storeId);
        return reportRepository.GetStockAuditAsync(SavedTimeRange.Create(fromDate, fromTime, toDate, toTime), storeId, status, StockRowLimit, cancellationToken);
    }

    public Task<CutSizeResponse> GetCutSizeAsync(CutSizeFilter filter, CancellationToken cancellationToken)
    {
        if (filter.MinimumMissingSizes < 1)
            throw new DomainException(ErrorKind.Validation, "Enter 1 or more missing sizes.");
        EnsureStoreScope(filter.StoreId);
        return reportRepository.GetCutSizeAsync(filter, StockRowLimit, cancellationToken);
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
