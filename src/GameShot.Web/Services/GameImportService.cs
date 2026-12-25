using System.Text.RegularExpressions;
using GameShot.Web.Data;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Services.Igdb;
using Microsoft.EntityFrameworkCore;

namespace GameShot.Web.Services;

/// <summary>가져오기 화면의 게임 한 줄</summary>
/// <param name="ProductId">이미 가져온 게임이면 그 상품 번호</param>
/// <param name="SameTitle">직접 등록한 상품 중 제목이 같은 것이 있는지</param>
public record ImportCandidate(
    long IgdbId,
    string Title,
    string OriginalTitle,
    string? CoverUrl,
    string? Publisher,
    string? GenreName,
    DateOnly? ReleaseDate,
    string? ReleaseText,
    IReadOnlyList<Platform> Platforms,
    int? ProductId,
    bool SameTitle);

/// <summary>
/// IGDB에서 게임 정보를 찾아 비공개 상품으로 등록한다. 가격·재고는 IGDB에 없으므로
/// 옵션은 0원·재고 0·판매중지로 만들고, 관리자가 채운 뒤 공개한다.
/// </summary>
public partial class GameImportService(ApplicationDbContext db, IgdbClient igdb, IImageStorage images)
{
    public const int MaxScreenshots = 4;

    public bool IsConfigured => igdb.IsConfigured;

    public async Task<IReadOnlyList<ImportCandidate>> SearchAsync(string text, string? platformCode, CancellationToken ct = default) =>
        await ToCandidatesAsync(await igdb.SearchAsync(text, IgdbPlatforms(platformCode), ct), ct);

    public async Task<IReadOnlyList<ImportCandidate>> ListAsync(IgdbList list, string? platformCode, CancellationToken ct = default) =>
        await ToCandidatesAsync(await igdb.ListAsync(list, IgdbPlatforms(platformCode), ct), ct);

    public async Task<AdminResult> ImportAsync(long igdbId, IReadOnlyCollection<int> platformIds, bool withScreenshots, CancellationToken ct = default)
    {
        if (await db.Products.AnyAsync(p => p.IgdbId == igdbId, ct))
        {
            return AdminResult.Fail("이미 가져온 게임입니다.");
        }
        if (await igdb.GetAsync(igdbId, ct) is not { } game || string.IsNullOrWhiteSpace(game.Name))
        {
            return AdminResult.Fail("IGDB에 없는 게임입니다.");
        }
        var platforms = (await SupportedPlatformsAsync(game, ct)).Where(p => platformIds.Contains(p.Id)).ToList();
        if (platforms.Count == 0)
        {
            return AdminResult.Fail("이 게임이 나온 플랫폼을 하나 이상 고르세요.");
        }

        var slug = await FreeSlugAsync(game.Slug ?? game.Name, igdbId, ct);
        var genreName = IgdbCatalog.GenreName(game);
        var product = new Product
        {
            IgdbId = igdbId,
            Title = Cut(IgdbCatalog.KoreanTitle(game) ?? game.Name, 200)!,
            Slug = slug,
            Publisher = Cut(IgdbCatalog.Publisher(game), 100),
            ReleaseDate = IgdbCatalog.ReleaseDate(game, platforms.Select(p => IgdbCatalog.PlatformIds[p.Code]).ToList()),
            GenreId = genreName is null ? null : await db.Genres.Where(g => g.Name == genreName).Select(g => (int?)g.Id).FirstOrDefaultAsync(ct),
            Description = Cut(game.Summary, 10_000),
            IsPublished = false,
            ShowCaseFrame = true, // IGDB 표지는 평평한 그림이다
        };
        foreach (var platform in platforms)
        {
            product.Variants.Add(new ProductVariant
            {
                PlatformId = platform.Id,
                Sku = await FreeSkuAsync(platform.Code, slug, ct),
                IsActive = false,
            });
        }

        foreach (var cover in IgdbCatalog.CoverImageIds(game))
        {
            product.ThumbnailPath ??= await SaveImageAsync(cover, "cover_big_2x", ct);
        }
        if (withScreenshots)
        {
            foreach (var shot in game.Screenshots.Take(MaxScreenshots))
            {
                if (await SaveImageAsync(shot.ImageId, "720p", ct) is { } path)
                {
                    product.Images.Add(new ProductImage { Path = path, SortOrder = product.Images.Count });
                }
            }
        }

        db.Products.Add(product);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (!ct.IsCancellationRequested)
        {
            // 버튼을 두 번 눌러 동시에 들어온 경우 고유 인덱스가 막는다. 다른 원인이면 그대로 던진다
            db.ChangeTracker.Clear();
            if (await db.Products.AnyAsync(p => p.IgdbId == igdbId, ct))
            {
                return AdminResult.Fail("이미 가져온 게임입니다.");
            }
            throw;
        }

        var note = product.ThumbnailPath is null ? " 표지 이미지는 받지 못했으니 직접 올려 주세요." : "";
        return AdminResult.Ok($"'{product.Title}'을(를) 비공개로 가져왔습니다. 옵션마다 가격·재고를 넣고 '판매중'을 켠 뒤 공개하세요.{note}", product.Id);
    }

    private static List<int> IgdbPlatforms(string? code) =>
        code is not null && IgdbCatalog.PlatformIds.TryGetValue(code, out var id) ? [id] : [.. IgdbCatalog.PlatformIds.Values];

    private async Task<List<Platform>> SupportedPlatformsAsync(IgdbGame game, CancellationToken ct) =>
        Supported(await db.Platforms.AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct), game);

    private static List<Platform> Supported(List<Platform> all, IgdbGame game) =>
        all.Where(p => IgdbCatalog.PlatformIds.TryGetValue(p.Code, out var id) && game.Platforms.Contains(id)).ToList();

    private async Task<IReadOnlyList<ImportCandidate>> ToCandidatesAsync(IReadOnlyList<IgdbGame> games, CancellationToken ct)
    {
        if (games.Count == 0)
        {
            return [];
        }
        var platforms = await db.Platforms.AsNoTracking().OrderBy(p => p.SortOrder).ToListAsync(ct);
        var ids = games.Select(g => (long?)g.Id).ToList();
        var imported = await db.Products.Where(p => ids.Contains(p.IgdbId))
            .ToDictionaryAsync(p => p.IgdbId!.Value, p => p.Id, ct);
        var titles = games.SelectMany(g => new[] { g.Name, IgdbCatalog.KoreanTitle(g) }).OfType<string>().Distinct().ToList();
        var taken = (await db.Products.Where(p => titles.Contains(p.Title)).Select(p => p.Title).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return games.Select(g =>
        {
            var korean = IgdbCatalog.KoreanTitle(g);
            var supported = Supported(platforms, g);
            var date = IgdbCatalog.ReleaseDate(g, supported.Select(p => IgdbCatalog.PlatformIds[p.Code]).ToList());
            var isImported = imported.TryGetValue(g.Id, out var productId);
            return new ImportCandidate(
                g.Id, korean ?? g.Name, g.Name,
                IgdbClient.ImageUrl(IgdbCatalog.CoverImageIds(g).FirstOrDefault(), "cover_big"),
                IgdbCatalog.Publisher(g), IgdbCatalog.GenreName(g), date,
                date is null ? g.ReleaseDates.OrderBy(r => r.Date ?? long.MaxValue).Select(r => r.Human).FirstOrDefault() : null,
                supported,
                isImported ? productId : null,
                !isImported && (taken.Contains(g.Name) || (korean is not null && taken.Contains(korean))));
        }).ToList();
    }

    private async Task<string?> SaveImageAsync(string? imageId, string size, CancellationToken ct)
    {
        if (await igdb.DownloadImageAsync(imageId, size, ct) is not { } bytes)
        {
            return null;
        }
        using var stream = new MemoryStream(bytes);
        return (await images.SaveProductImageAsync(stream, $"{imageId}.jpg", ct)).Path;
    }

    private async Task<string> FreeSlugAsync(string source, long igdbId, CancellationToken ct)
    {
        var slug = NotSlug().Replace(source.ToLowerInvariant(), "-").Trim('-');
        slug = slug.Length == 0 ? $"game-{igdbId}" : Cut(slug, 180)!.TrimEnd('-');
        return await db.Products.AnyAsync(p => p.Slug == slug, ct) ? $"{slug}-{igdbId}" : slug;
    }

    private async Task<string> FreeSkuAsync(string platformCode, string slug, CancellationToken ct)
    {
        // SKU는 50자까지. 겹치면 뒤에 번호를 붙인다
        var name = Cut(slug.ToUpperInvariant(), 34)!.TrimEnd('-');
        var stem = $"{platformCode.ToUpperInvariant()}-{name}-NEW";
        var sku = stem;
        for (var n = 2; await db.ProductVariants.AnyAsync(v => v.Sku == sku, ct); n++)
        {
            sku = $"{stem}-{n}";
        }
        return sku;
    }

    private static string? Cut(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > max ? t[..max] : t;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}
