using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.BLL.Inventory.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Inventory;

/// <summary>Shopping Bags: the free bags each store holds, the bags used day by day, and adding or removing stock. A sale takes bags out when it is saved.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.Inventory.Root)]
public sealed class ShoppingBagsController(ShoppingBagService shoppingBagService) : ControllerBase
{
    [HttpGet(ApiRoutes.Inventory.ShoppingBagStock)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.View)]
    public async Task<ActionResult<IReadOnlyList<ShoppingBagStockResponse>>> ListStock(CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.ListStockAsync(cancellationToken));

    /// <summary>The bags added, used by sales, removed and left, one row per store and day.</summary>
    [HttpGet(ApiRoutes.Inventory.ShoppingBagDaily)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.View)]
    public async Task<ActionResult<ShoppingBagDailyResponse>> ListDaily(
        [FromQuery] Guid? storeId, [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.ListDailyAsync(storeId, fromDate, toDate, cancellationToken));

    [HttpPost(ApiRoutes.Inventory.ShoppingBagAdditions)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.Add)]
    public async Task<ActionResult<ShoppingBagStockResponse>> Add(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.AddAsync(request, cancellationToken));

    [HttpPost(ApiRoutes.Inventory.ShoppingBagRemovals)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.Edit)]
    public async Task<ActionResult<ShoppingBagStockResponse>> Remove(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.RemoveAsync(request, cancellationToken));
}
