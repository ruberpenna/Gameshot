namespace GameShot.Web.Services.Igdb;

/// <summary>IGDB의 값을 우리 쇼핑몰 값(플랫폼·장르·제목·발매일)으로 옮기는 규칙</summary>
public static class IgdbCatalog
{
    /// <summary>우리 플랫폼 코드 → IGDB 플랫폼 번호</summary>
    public static readonly IReadOnlyDictionary<string, int> PlatformIds = new Dictionary<string, int>
    {
        ["ps5"] = 167,
        ["ps4"] = 48,
        ["switch2"] = 508,
        ["switch"] = 130,
        ["xbox"] = 169,
    };

    // 게임 하나에 장르가 여러 개라서, 쇼핑몰 분류로 더 뚜렷한 것부터 고른다
    private static readonly (int IgdbId, string Genre)[] GenreRules =
    [
        (7, "리듬·음악"),
        (12, "RPG"),
        (5, "슈팅"),
        (10, "레이싱"),    // 운전이 섞인 게임(GTA 등)이 레이싱이 되지 않게 슈팅 뒤
        (14, "스포츠"),    // 그란 투리스모처럼 둘 다 붙으면 레이싱
        (4, "액션"),      // 대전 격투
        (25, "액션"),     // 핵앤슬래시
        (8, "액션"),      // 플랫포머
        (31, "어드벤처"),
        (34, "어드벤처"), // 비주얼 노벨
        (9, "퍼즐"),      // 퍼즐이 섞인 모험 게임(젤다 등)이 퍼즐이 되지 않게 어드벤처 뒤
        (33, "액션"),     // 아케이드
    ];

    public static string? GenreName(IgdbGame game) =>
        GenreRules.Where(r => game.Genres.Contains(r.IgdbId)).Select(r => r.Genre).FirstOrDefault();

    /// <summary>등록된 한국어 제목. 없으면 null</summary>
    public static string? KoreanTitle(IgdbGame game) =>
        game.GameLocalizations
            .Where(IsKorean)
            .Select(l => l.Name)
            .Concat(game.AlternativeNames.Where(a => Has(a.Comment, "korean")).Select(a => a.Name))
            .FirstOrDefault(HasHangul)?.Trim();

    /// <summary>표지 후보. 한국판이 있으면 먼저, 없거나 받지 못하면 기본 표지</summary>
    public static IEnumerable<string> CoverImageIds(IgdbGame game) =>
        game.GameLocalizations.Where(IsKorean).Select(l => l.Cover?.ImageId)
            .Append(game.Cover?.ImageId)
            .OfType<string>()
            .Distinct();

    public static string? Publisher(IgdbGame game) =>
        (game.InvolvedCompanies.FirstOrDefault(c => c.Publisher) ?? game.InvolvedCompanies.FirstOrDefault(c => c.Developer))
        ?.Company?.Name;

    /// <summary>고른 플랫폼의 발매일. 한국 → 전 세계 → 가장 이른 날 순서이고, 날짜까지 정해진 것만 쓴다.</summary>
    public static DateOnly? ReleaseDate(IgdbGame game, IReadOnlyCollection<int> platforms) =>
        game.ReleaseDates
            .Where(r => r is { DateFormat: 0, Date: not null, Platform: not null } && platforms.Contains(r.Platform.Value))
            .OrderBy(r => r.ReleaseRegion?.Region switch { "korea" => 0, "worldwide" => 1, _ => 2 })
            .ThenBy(r => r.Date)
            .Select(r => (DateOnly?)DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(r.Date!.Value).UtcDateTime))
            .FirstOrDefault();

    public static bool HasHangul(string? s) => s is not null && s.Any(c => c is >= '가' and <= '힣');

    private static bool IsKorean(IgdbLocalization l) =>
        l.Region is { } r && (Has(r.Name, "korea") || Has(r.Identifier, "kr"));

    private static bool Has(string? s, string part) => s?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;
}
