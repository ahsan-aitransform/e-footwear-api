using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Contracts;

namespace EFootwear.BLL.Reports.Abstractions;

/// <summary>The business reports: Sales Summary, Sales by Product and Stock Position. Read-only; the rows are grouped by the database.</summary>
public interface IBusinessReportRepository
{
    Task<IReadOnlyList<SalesSummaryRowResponse>> GetSalesSummaryAsync(SavedTimeRange savedRange, Guid? storeId, string groupByCode, CancellationToken cancellationToken);

    Task<SalesByProductResponse> GetSalesByProductAsync(SavedTimeRange savedRange, Guid? storeId, int rowLimit, CancellationToken cancellationToken);

    Task<StockPositionResponse> GetStockPositionAsync(StockPositionFilter filter, int rowLimit, CancellationToken cancellationToken);

    Task<DeadStockResponse> GetDeadStockAsync(SavedTimeRange savedRange, Guid? storeId, decimal minimumQuantitySold, int rowLimit, CancellationToken cancellationToken);
}
