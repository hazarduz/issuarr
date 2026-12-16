using Issuarr.Core.Updates;
using Microsoft.AspNetCore.Mvc;

namespace Issuarr.Host.Api.V1;

public record ApplyUpdateRequest(string Version);

/// <summary>
/// Admin-only OTA update endpoints (protected by AuthGate, which denies readers).
/// </summary>
[ApiController]
[Route("api/v1/update")]
public class UpdateController(IUpdateService updates) : ControllerBase
{
    [HttpGet("status")]
    public Task<UpdateStatusResult> Status(CancellationToken ct) => updates.GetStatusAsync(ct);

    [HttpGet("check")]
    public async Task<ActionResult<UpdateCheckResult>> Check(CancellationToken ct)
    {
        try
        {
            return await updates.CheckForUpdateAsync(ct);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = e is TaskCanceledException ? "Timed out contacting GitHub." : e.Message });
        }
    }

    [HttpPost("apply")]
    public async Task<ActionResult<ApplyUpdateResult>> Apply([FromBody] ApplyUpdateRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Version))
        {
            return ValidationProblem("version is required");
        }

        try
        {
            return await updates.ApplyUpdateAsync(req.Version.Trim(), ct);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or DockerApiException or HttpRequestException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = e.Message });
        }
    }
}
