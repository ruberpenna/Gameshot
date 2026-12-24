using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;

namespace GameShot.Web.Areas.Admin.Models;

public class GameImportViewModel
{
    public string? Q { get; init; }
    /// <summary>upcoming(발매 예정) 또는 recent(최근 발매). 검색 중이면 null</summary>
    public string? List { get; init; }
    public string? Platform { get; init; }
    public required bool IsConfigured { get; init; }
    public required IReadOnlyList<Platform> Platforms { get; init; }
    public IReadOnlyList<ImportCandidate> Games { get; init; } = [];
    public string? Error { get; init; }
}
