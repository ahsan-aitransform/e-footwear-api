using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Dashboards;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Dashboards;

/// <summary>The Dashboard. Every company user may open it; the service leaves out what their role and permissions do not allow.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.Dashboard.Root)]
public sealed class DashboardController(DashboardService dashboardService) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<DashboardResponse>> Get(
        [FromQuery] DateOnly? fromDate, [FromQuery] TimeOnly? fromTime, [FromQuery] DateOnly? toDate, [FromQuery] TimeOnly? toTime, [FromQuery] Guid? storeId,
        CancellationToken cancellationToken) =>
        Ok(await dashboardService.GetAsync(fromDate, fromTime, toDate, toTime, storeId, cancellationToken));
}
