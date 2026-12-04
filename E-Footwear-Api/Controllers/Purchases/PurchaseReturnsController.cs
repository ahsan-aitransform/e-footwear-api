using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.BLL.Inventory.Services;
using EFootwear.BLL.Purchases.Contracts;
using EFootwear.BLL.Purchases.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Purchases;

/// <summary>Purchase Return (goods go back to a vendor) and the Purchase Return Report. Saving also needs the legacy PURCHASE_CREATE code, which the database function checks again.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.PurchaseReturns.Root)]
public sealed class PurchaseReturnsController(PurchaseReturnService purchaseReturnService, InventoryLookupService inventoryLookupService) : ControllerBase
{
    [HttpPost]
    [RequirePermission(PermissionCodes.Invoice.PurchaseReturn.Add)]
    [RequirePermission(PermissionCodes.RestrictedOperations.Purchases.PurchaseCreate)]
    public async Task<ActionResult<PurchaseReturnResponse>> Create(CreatePurchaseReturnRequest request, CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created, await purchaseReturnService.CreateAsync(request, cancellationToken));

    [HttpGet(ApiRoutes.PurchaseReturns.ById)]
    [RequirePermission(PermissionCodes.Invoice.PurchaseReturn.View)]
    public async Task<ActionResult<PurchaseReturnResponse>> Get(Guid documentId, CancellationToken cancellationToken) =>
        Ok(await purchaseReturnService.GetAsync(documentId, cancellationToken));

    [HttpGet(ApiRoutes.PurchaseReturns.Report)]
    [RequirePermission(PermissionCodes.Reports.PurchaseReturnReport.View)]
    public async Task<ActionResult<PurchaseReturnReportResponse>> GetReport(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] Guid? storeId, [FromQuery] Guid? vendorId,
        [FromQuery] Guid? categoryId, [FromQuery] Guid? brandId, [FromQuery] Guid? seasonId, [FromQuery] Guid? genderId, CancellationToken cancellationToken) =>
        Ok(await purchaseReturnService.GetReportAsync(new PurchaseReturnReportFilter(storeId, vendorId, fromDate, toDate, categoryId, brandId, seasonId, genderId), cancellationToken));

    [HttpGet(ApiRoutes.PurchaseReturns.ItemByBarcode)]
    [RequirePermission(PermissionCodes.Invoice.PurchaseReturn.Add)]
    public async Task<ActionResult<InventoryItemResponse>> FindItemByBarcode([FromQuery] Guid storeId, [FromQuery] string? barcode, CancellationToken cancellationToken) =>
        Ok(await inventoryLookupService.FindItemByBarcodeAsync(storeId, barcode, cancellationToken));

    [HttpGet(ApiRoutes.PurchaseReturns.ItemSearch)]
    [RequirePermission(PermissionCodes.Invoice.PurchaseReturn.Add)]
    public async Task<ActionResult<IReadOnlyList<InventoryItemResponse>>> SearchItems([FromQuery] Guid storeId, [FromQuery] string? searchText, CancellationToken cancellationToken) =>
        Ok(await inventoryLookupService.SearchItemsAsync(storeId, searchText, cancellationToken));
}
