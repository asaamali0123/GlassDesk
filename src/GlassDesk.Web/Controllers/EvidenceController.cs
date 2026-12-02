using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GlassDesk.Web.Controllers;

[Authorize]
public class EvidenceController : Controller
{
    private readonly IEvidenceService _evidenceService;

    public EvidenceController(IEvidenceService evidenceService)
    {
        _evidenceService = evidenceService;
    }

    [HttpGet]
    public async Task<IActionResult> Download(string id)
    {
        var result = await _evidenceService.GetAuthorizedDownloadAsync(id, User);

        if (!result.Success || result.FileStream == null)
        {
            if (result.StatusCode == StatusCodes.Status403Forbidden)
            {
                return Forbid();
            }

            return NotFound(result.ErrorMessage ?? "Evidence attachment was not found.");
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.FileStream, result.ContentType ?? "application/octet-stream", result.DownloadFileName);
    }
}