using GameShot.Web.Areas.Admin.Models;
using GameShot.Web.Services;
using GameShot.Web.Services.Igdb;
using Microsoft.AspNetCore.Mvc;

namespace GameShot.Web.Areas.Admin.Controllers;

[Route("admin/products/import")]
public class GameImportController(GameImportService import, CatalogService catalog, ILogger<GameImportController> logger) : AdminController
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, string? list, string? platform, CancellationToken ct)
    {
        q = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        list = q is not null ? null : list == "recent" ? "recent" : "upcoming";

        IReadOnlyList<ImportCandidate> games = [];
        string? error = null;
        if (import.IsConfigured)
        {
            try
            {
                games = q is not null
                    ? await import.SearchAsync(q, platform, ct)
                    : await import.ListAsync(list == "recent" ? IgdbList.Recent : IgdbList.Upcoming, platform, ct);
            }
            catch (IgdbException ex)
            {
                logger.LogWarning(ex, "IGDB 조회 실패: {Message}", ex.Message);
                error = ex.Message;
            }
        }

        return View(new GameImportViewModel
        {
            Q = q,
            List = list,
            Platform = platform,
            IsConfigured = import.IsConfigured,
            Platforms = await catalog.GetPlatformsAsync(ct),
            Games = games,
            Error = error,
        });
    }

    [HttpPost("")]
    public async Task<IActionResult> Import(long igdbId, int[] platformIds, bool screenshots, string? q, string? list, string? platform, CancellationToken ct)
    {
        AdminResult result;
        try
        {
            result = await import.ImportAsync(igdbId, platformIds, screenshots, ct);
        }
        catch (IgdbException ex)
        {
            logger.LogWarning(ex, "IGDB 가져오기 실패: {Message}", ex.Message);
            result = AdminResult.Fail(ex.Message);
        }

        Flash(result.Success, result.Message);
        return result.Success
            ? RedirectToAction("Edit", "Products", new { id = result.Id })
            : RedirectToAction(nameof(Index), new { q, list, platform });
    }
}
