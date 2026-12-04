using EFootwear.BLL.Common;
using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.BLL.Reports.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Reports;

/// <summary>The Sales Report, Stock Position, Cut Size, Dead Stock and the Stock Audit Report. Read-only. Leaving <c>storeId</c> empty means "all stores the caller may see".</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.BusinessReports.Root)]
public sealed class BusinessReportsController(BusinessReportService businessReportService) : ControllerBase
{
    [HttpGet(ApiRoutes.BusinessReports.SalesSummary)]
    [RequirePermission(PermissionCodes.Reports.SaleReport.View)]
    public async Task<ActionResult<SalesSummaryResponse>> GetSalesSummary(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? product, [FromQuery] Guid? vendorId, [FromQuery] Guid? categoryId, [FromQuery] Guid? genderId,
        [FromQuery] Guid? seasonId, [FromQuery] Guid? salesmanId, [FromQuery] Guid? brandId, [FromQuery] string? groupBy, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesSummaryAsync(fromDate, toDate, fromTime, toTime,
            new SalesReportFilter(storeId, product, vendorId, categoryId, genderId, seasonId, salesmanId, brandId), groupBy, cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.SalesByGroup)]
    [RequirePermission(PermissionCodes.Reports.SaleReport.View)]
    public async Task<ActionResult<SalesByGroupResponse>> GetSalesByGroup(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? product, [FromQuery] Guid? vendorId, [FromQuery] Guid? categoryId, [FromQuery] Guid? genderId,
        [FromQuery] Guid? seasonId, [FromQuery] Guid? salesmanId, [FromQuery] Guid? brandId, [FromQuery] string? dimension, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesByGroupAsync(fromDate, toDate, fromTime, toTime,
            new SalesReportFilter(storeId, product, vendorId, categoryId, genderId, seasonId, salesmanId, brandId), dimension, cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.SalesInvoices)]
    [RequirePermission(PermissionCodes.Reports.SaleReport.View)]
    public async Task<ActionResult<SalesInvoiceReportResponse>> GetSalesInvoices(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? product, [FromQuery] Guid? vendorId, [FromQuery] Guid? categoryId, [FromQuery] Guid? genderId,
        [FromQuery] Guid? seasonId, [FromQuery] Guid? salesmanId, [FromQuery] Guid? brandId, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesInvoicesAsync(fromDate, toDate, fromTime, toTime,
            new SalesReportFilter(storeId, product, vendorId, categoryId, genderId, seasonId, salesmanId, brandId), cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.SalesFilterOptions)]
    [RequirePermission(PermissionCodes.Reports.SaleReport.View)]
    public async Task<ActionResult<SalesFilterOptionsResponse>> GetSalesFilterOptions(CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetSalesFilterOptionsAsync(cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.StockPosition)]
    [RequirePermission(PermissionCodes.Reports.StockValueReport.View)]
    public async Task<ActionResult<StockPositionResponse>> GetStockPosition(
        [FromQuery] Guid? storeId, [FromQuery] Guid? categoryId, [FromQuery] Guid? brandId, [FromQuery] Guid? seasonId, [FromQuery] Guid? genderId,
        [FromQuery] string? groupBy, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetStockPositionAsync(new StockPositionFilter(storeId, categoryId, brandId, seasonId, genderId, groupBy ?? "STORE"), cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.StockAging)]
    [RequirePermission(PermissionCodes.Reports.AgingReport.View)]
    public async Task<ActionResult<StockAgingResponse>> GetStockAging(
        [FromQuery] Guid? storeId, [FromQuery] Guid? categoryId, [FromQuery] Guid? brandId, [FromQuery] Guid? seasonId, [FromQuery] Guid? genderId, [FromQuery] DateOnly? asOfDate,
        CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetStockAgingAsync(new StockAgingFilter(storeId, categoryId, brandId, seasonId, genderId, asOfDate), cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.CutSize)]
    [RequirePermission(PermissionCodes.Reports.CutSizeReport.View)]
    public async Task<ActionResult<CutSizeResponse>> GetCutSize(
        [FromQuery] Guid? storeId, [FromQuery] Guid? categoryId, [FromQuery] Guid? brandId, [FromQuery] Guid? seasonId, [FromQuery] Guid? genderId,
        [FromQuery] int? minimumMissingSizes, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetCutSizeAsync(new CutSizeFilter(storeId, categoryId, brandId, seasonId, genderId, minimumMissingSizes ?? 1), cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.DeadStock)]
    [RequirePermission(PermissionCodes.Reports.DeadStockReport.View)]
    public async Task<ActionResult<DeadStockResponse>> GetDeadStock(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] decimal? minimumQuantitySold, [FromQuery] ProductAttributeFilter attributes, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetDeadStockAsync(fromDate, toDate, fromTime, toTime, storeId, minimumQuantitySold, attributes, cancellationToken));

    [HttpGet(ApiRoutes.BusinessReports.StockAudit)]
    [RequirePermission(PermissionCodes.Reports.StockAuditReport.View)]
    public async Task<ActionResult<StockAuditReportResponse>> GetStockAudit(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? statusCode, CancellationToken cancellationToken) =>
        Ok(await businessReportService.GetStockAuditAsync(fromDate, toDate, fromTime, toTime, storeId, statusCode, cancellationToken));
}
