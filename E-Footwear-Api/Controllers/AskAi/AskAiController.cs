using System.Text.Json;
using System.Text.Json.Serialization;
using E_Footwear_Api.Authorization;
using E_Footwear_Api.Errors;
using E_Footwear_Api.Routing;
using EFootwear.BLL.AskAi.Contracts;
using EFootwear.BLL.AskAi.Services;
using EFootwear.Domain.Common;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.AskAi;

/// <summary>
/// Ask AI (Dashboards > Ask AI): questions about the company's data in plain words. The answer streams as newline-delimited JSON
/// (one <see cref="AskAiStreamEvent"/> per line) so the screen can show progress; the last line is a "done" or an "error" event.
/// Before the stream starts the endpoint can still answer 503 (not set up on this server) or 429 (hourly limit of the person).
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.AskAi.Root)]
public sealed class AskAiController(AskAiService askAiService) : ControllerBase
{
    private const string NewlineDelimitedJsonContentType = "application/x-ndjson; charset=utf-8";

    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [HttpGet(ApiRoutes.AskAi.Status)]
    [RequirePermission(PermissionCodes.Dashboards.AskAi.View)]
    public async Task<ActionResult<AskAiStatusResponse>> GetStatus(CancellationToken cancellationToken) =>
        Ok(await askAiService.GetStatusAsync(cancellationToken));

    [HttpPost(ApiRoutes.AskAi.Questions)]
    [RequirePermission(PermissionCodes.Dashboards.AskAi.View)]
    [Produces(NewlineDelimitedJsonContentType)]
    public async Task Ask(AskAiQuestionRequest request, CancellationToken cancellationToken)
    {
        switch (await askAiService.GetAvailabilityAsync(request, cancellationToken))
        {
            case AskAiAvailability.NotConfigured:
                await ProblemDetailsWriter.WriteAsync(HttpContext, StatusCodes.Status503ServiceUnavailable, "Ask AI is not set up",
                    UserMessages.AskAiNotConfigured, ErrorCodes.AskAiNotConfigured, cancellationToken);
                return;
            case AskAiAvailability.HourlyLimitReached:
                await ProblemDetailsWriter.WriteAsync(HttpContext, StatusCodes.Status429TooManyRequests, "Too many questions",
                    UserMessages.AskAiHourlyLimitReached, ErrorCodes.TooManyRequests, cancellationToken);
                return;
        }

        Response.ContentType = NewlineDelimitedJsonContentType;
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers["X-Accel-Buffering"] = "no";   // a reverse proxy must pass each line on at once
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        await foreach (var streamEvent in askAiService.AskAsync(request, cancellationToken))
        {
            await JsonSerializer.SerializeAsync(Response.Body, streamEvent, StreamJson, cancellationToken);
            await Response.Body.WriteAsync("\n"u8.ToArray(), cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }
}
