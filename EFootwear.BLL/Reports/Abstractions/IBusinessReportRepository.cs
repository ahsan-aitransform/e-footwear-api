using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Contracts;

namespace EFootwear.BLL.Reports.Abstractions;

/// <summary>The business reports: Sales Summary, Sales by Product and Stock Position. Read-only; the rows are grouped by the database.</summary>
public interface IBusinessReportRepository
{
    Task<IReadOnlyList<SalesSummaryRowResponse>> GetSalesSummaryAsync(SavedTimeRange savedRange, SalesReportFilter filter, string groupByCode, CancellationToken cancellationToken);

    Task<SalesByGroupResponse> GetSalesByGroupAsync(SavedTimeRange savedRange, SalesReportFilter filter, string dimensionCode, int rowLimit, CancellationToken cancellationToken, bool isTopByQuantity = false);

    Task<SalesInvoiceReportResponse> GetSalesInvoicesAsync(SavedTimeRange savedRange, SalesReportFilter filter, int rowLimit, CancellationToken cancellationToken);

    Task<SalesFilterOptionsResponse> GetSalesFilterOptionsAsync(CancellationToken cancellationToken);

    Task<StockPositionResponse> GetStockPositionAsync(StockPositionFilter filter, int rowLimit, CancellationToken cancellationToken);

    Task<StockAgingResponse> GetStockAgingAsync(StockAgingFilter filter, int rowLimit, CancellationToken cancellationToken);

    Task<CutSizeResponse> GetCutSizeAsync(CutSizeFilter filter, int rowLimit, CancellationToken cancellationToken);

    Task<DeadStockResponse> GetDeadStockAsync(SavedTimeRange savedRange, Guid? storeId, decimal minimumQuantitySold, ProductAttributeFilter attributes, int rowLimit, CancellationToken cancellationToken);

    Task<StockAuditReportResponse> GetStockAuditAsync(SavedTimeRange savedRange, Guid? storeId, string? statusCode, int rowLimit, CancellationToken cancellationToken);
}
