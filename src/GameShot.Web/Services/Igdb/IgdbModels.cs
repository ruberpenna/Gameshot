namespace GameShot.Web.Services.Igdb;

// IGDB 응답 모양 (snake_case JSON). 필요한 필드만 받는다

public record IgdbGame
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string? Slug { get; init; }
    public string? Summary { get; init; }
    public int[] Platforms { get; init; } = [];
    public int[] Genres { get; init; } = [];
    public IgdbImage? Cover { get; init; }
    public IgdbImage[] Screenshots { get; init; } = [];
    public IgdbCompanyRole[] InvolvedCompanies { get; init; } = [];
    public IgdbReleaseDate[] ReleaseDates { get; init; } = [];
    public IgdbLocalization[] GameLocalizations { get; init; } = [];
    public IgdbAlternativeName[] AlternativeNames { get; init; } = [];
}

public record IgdbImage(string? ImageId);

public record IgdbNamed(string? Name);

public record IgdbCompanyRole(bool Publisher, bool Developer, IgdbNamed? Company);

/// <param name="Date">UTC 기준 유닉스 초</param>
/// <param name="DateFormat">0이면 날짜까지 정해진 것. 나머지는 월·분기·연도만 알거나 미정</param>
public record IgdbReleaseDate(int? Platform, long? Date, int? DateFormat, string? Human, IgdbReleaseRegion? ReleaseRegion);

public record IgdbReleaseRegion(string? Region);

public record IgdbLocalization(string? Name, IgdbRegion? Region, IgdbImage? Cover = null);

public record IgdbRegion(string? Name, string? Identifier);

public record IgdbAlternativeName(string? Name, string? Comment);
