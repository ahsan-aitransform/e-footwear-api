using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.BLL.Reports.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Reports;

/// <summary>Sales Summary, Sales by Product, Stock Position and Dead Stock. Read-only. Leaving <c>storeId</c> empty means "all stores the caller may see".</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.BusinessReports.Root)]
public sealed class BusinessReportsController(BusinessReportService businessReportService) : ControllerBase
{
    [HttpGet(ApiRoutes.BusinessReports.SalesSummary)]
    [RequirePermission(PermissionCodes.Reports.SaleReport.View)]
    public async Task<ActionResult<SalesSummaryResponse>> GetSalesSummary(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? groupBy, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesSummaryAsync(fromDate, toDate, fromTime, toTime, storeId, groupBy, cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.SalesByProduct)]
    [RequirePermission(PermissionCodes.Reports.ProductPerformanceByStoreReport.View)]
    public async Task<ActionResult<SalesByProductResponse>> GetSalesByProduct(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesByProductAsync(fromDate, toDate, fromTime, toTime, storeId, cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.StockPosition)]
    [RequirePermission(PermissionCodes.Reports.StockValueReport.View)]
    public async Task<ActionResult<StockPositionResponse>> GetStockPosition(
        [FromQuery] Guid? storeId, [FromQuery] Guid? categoryId, [FromQuery] Guid? brandId, [FromQuery] Guid? seasonId, [FromQuery] Guid? genderId,
        [FromQuery] string? groupBy, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetStockPositionAsync(new StockPositionFilter(storeId, categoryId, brandId, seasonId, genderId, groupBy ?? "STORE"), cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.DeadStock)]
    [RequirePermission(PermissionCodes.Reports.DeadStockReport.View)]
    public async Task<ActionResult<DeadStockResponse>> GetDeadStock(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] decimal? minimumQuantitySold, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetDeadStockAsync(fromDate, toDate, fromTime, toTime, storeId, minimumQuantitySold, cancellationToken));
}
