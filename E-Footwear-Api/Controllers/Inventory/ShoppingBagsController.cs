using E_Footwear_Api.Authorization;
using E_Footwear_Api.Binding;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Common;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.BLL.Inventory.Services;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Inventory;

/// <summary>Shopping Bags: the free bags each store holds, their history, and adding or removing stock. A sale takes bags out when it is saved.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.Inventory.Root)]
public sealed class ShoppingBagsController(ShoppingBagService shoppingBagService) : ControllerBase
{
    [HttpGet(ApiRoutes.Inventory.ShoppingBagStock)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.View)]
    public async Task<ActionResult<IReadOnlyList<ShoppingBagStockResponse>>> ListStock(CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.ListStockAsync(cancellationToken));

    [HttpGet(ApiRoutes.Inventory.ShoppingBagMovements)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.View)]
    public async Task<ActionResult<PagedResult<ShoppingBagMovementResponse>>> ListMovements(
        [FromQuery] Guid? storeId, [FromQuery] PageQuery pageQuery, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.ListMovementsAsync(storeId, pageQuery.ToPageRequest(), cancellationToken));

    [HttpPost(ApiRoutes.Inventory.ShoppingBagAdditions)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.Add)]
    public async Task<ActionResult<ShoppingBagStockResponse>> Add(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.AddAsync(request, cancellationToken));

    [HttpPost(ApiRoutes.Inventory.ShoppingBagRemovals)]
    [RequirePermission(PermissionCodes.Inventory.ShoppingBags.Edit)]
    public async Task<ActionResult<ShoppingBagStockResponse>> Remove(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken) =>
        Ok(await shoppingBagService.RemoveAsync(request, cancellationToken));
}
