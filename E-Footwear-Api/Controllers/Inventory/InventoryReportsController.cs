using EFootwear.BLL.Common;
using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.BLL.Inventory.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Inventory;

/// <summary>The stock adjustment and transfer reports (docx 8.20, 8.21) and Stock Reconciliation. The claim and audit reports are served beside their own screens.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.Inventory.Root)]
public sealed class InventoryReportsController(InventoryReportService inventoryReportService) : ControllerBase
{
    [HttpGet(ApiRoutes.Inventory.StockAdjustmentReport)]
    [RequirePermission(PermissionCodes.Reports.StockAdjustmentReport.View)]
    public async Task<ActionResult<StockAdjustmentReportResponse>> GetAdjustmentReport(
        [FromQuery] StockAdjustmentSearchFilter filter, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime, [FromQuery] ProductAttributeFilter attributes, CancellationToken cancellationToken) =>
        Ok(await inventoryReportService.GetAdjustmentReportAsync(filter, fromTime, toTime, attributes, cancellationToken));

    [HttpGet(ApiRoutes.Inventory.StockTransferReport)]
    [RequirePermission(PermissionCodes.Reports.StockTransferReport.View)]
    public async Task<ActionResult<StockTransferReportResponse>> GetTransferReport([FromQuery] StockTransferReportFilter filter, [FromQuery] ProductAttributeFilter attributes, CancellationToken cancellationToken) =>
        Ok(await inventoryReportService.GetTransferReportAsync(filter, attributes, cancellationToken));

    [HttpGet(ApiRoutes.Inventory.StockReconciliation)]
    [RequirePermission(PermissionCodes.Inventory.StockReconciliation.View)]
    public async Task<ActionResult<StockReconciliationResponse>> Reconcile([FromQuery] Guid? storeId, CancellationToken cancellationToken) =>
        Ok(await inventoryReportService.ReconcileAsync(storeId, cancellationToken));
}
