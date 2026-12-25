using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace GameShot.Web.Services.Igdb;

/// <summary>관리자에게 그대로 보여줄 수 있는 IGDB 오류</summary>
public class IgdbException(string message, Exception? inner = null) : Exception(message, inner);

public enum IgdbList
{
    /// <summary>발매 예정</summary>
    Upcoming,
    /// <summary>최근 발매</summary>
    Recent,
}

/// <summary>요청들이 함께 쓰는 상태: 접속 토큰과 호출 간격 (IGDB는 1초에 4번까지만 받는다)</summary>
public sealed class IgdbSession(TimeProvider clock)
{
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly SemaphoreSlim _paceLock = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public TimeSpan Spacing { get; init; } = TimeSpan.FromMilliseconds(260);

    public async Task<string> GetTokenAsync(Func<Task<(string Token, TimeSpan Lifetime)>> request, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is null || clock.GetUtcNow() >= _expiresAt)
            {
                var (token, lifetime) = await request();
                _token = token;
                _expiresAt = clock.GetUtcNow() + lifetime - TimeSpan.FromMinutes(5);
            }
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>거절당한 토큰을 버린다. 그사이 다른 요청이 새로 받았으면 그대로 둔다.</summary>
    public void Discard(string token) => Interlocked.CompareExchange(ref _token, null, token);

    public async Task WaitTurnAsync(CancellationToken ct)
    {
        await _paceLock.WaitAsync(ct);
        // 자리를 간격만큼 붙잡아 두어 다음 호출이 그 뒤에 나가게 한다
        _ = Task.Delay(Spacing, CancellationToken.None).ContinueWith(_ => _paceLock.Release(), TaskScheduler.Default);
    }
}

/// <summary>IGDB API v4 호출. https://api-docs.igdb.com</summary>
public partial class IgdbClient(HttpClient http, IOptions<IgdbOptions> options, IgdbSession session, TimeProvider clock)
{
    private const string Fields =
        "fields name,slug,summary,platforms,genres,cover.image_id,screenshots.image_id," +
        "involved_companies.publisher,involved_companies.developer,involved_companies.company.name," +
        "release_dates.platform,release_dates.date,release_dates.date_format,release_dates.human,release_dates.release_region.region," +
        "game_localizations.name,game_localizations.cover.image_id,game_localizations.region.name,game_localizations.region.identifier," +
        "alternative_names.name,alternative_names.comment;";

    // 에디션·DLC·모드를 빼고 본편(번들·독립 확장·리메이크·리마스터·확장판·이식 포함)만. 42는 성인물 테마
    private const string OnlyGames = "version_parent = null & game_type = (0,3,4,8,9,10,11) & themes != (42)";

    private const int Limit = 40;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public bool IsConfigured => options.Value.IsConfigured;

    public async Task<IReadOnlyList<IgdbGame>> SearchAsync(string text, IReadOnlyCollection<int> platforms, CancellationToken ct = default)
    {
        var term = Clean(text);
        if (term.Length == 0 || platforms.Count == 0)
        {
            return [];
        }

        var where = $"{OnlyGames} & platforms = ({string.Join(',', platforms)})";
        if (!IgdbCatalog.HasHangul(term))
        {
            return await QueryAsync<IgdbGame>("games", $"search \"{term}\"; {Fields} where {where}; limit {Limit};", ct);
        }

        // search는 영문 제목 기준이라, 한글은 지역별 제목과 다른 이름에서 게임 번호를 먼저 찾는다
        var byLocal = await QueryAsync<GameRef>("game_localizations", $"fields game; where name ~ *\"{term}\"*; limit 100;", ct);
        var byAlias = await QueryAsync<GameRef>("alternative_names", $"fields game; where name ~ *\"{term}\"*; limit 100;", ct);
        var ids = byLocal.Concat(byAlias).Where(r => r.Game > 0).Select(r => r.Game).Distinct().ToList();
        return ids.Count == 0
            ? []
            : await QueryAsync<IgdbGame>("games", $"{Fields} where id = ({string.Join(',', ids)}) & {where}; limit {Limit};", ct);
    }

    /// <summary>발매 예정 또는 최근 90일 게임을 기대작(hypes) 순으로</summary>
    public Task<IReadOnlyList<IgdbGame>> ListAsync(IgdbList list, IReadOnlyCollection<int> platforms, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var range = list == IgdbList.Upcoming
            ? $"first_release_date > {now.ToUnixTimeSeconds()}"
            : $"first_release_date > {now.AddDays(-90).ToUnixTimeSeconds()} & first_release_date <= {now.ToUnixTimeSeconds()}";
        return QueryAsync<IgdbGame>("games",
            $"{Fields} where {OnlyGames} & platforms = ({string.Join(',', platforms)}) & {range} & hypes > 0; sort hypes desc; limit {Limit};", ct);
    }

    public async Task<IgdbGame?> GetAsync(long id, CancellationToken ct = default) =>
        (await QueryAsync<IgdbGame>("games", $"{Fields} where id = {id}; limit 1;", ct)).FirstOrDefault();

    /// <summary>이미지 주소. 번호 모양이 이상하면 null</summary>
    public static string? ImageUrl(string? imageId, string size) =>
        imageId is not null && ImageIdPattern().IsMatch(imageId)
            ? $"https://images.igdb.com/igdb/image/upload/t_{size}/{imageId}.jpg"
            : null;

    /// <summary>이미지를 내려받는다. 없거나 실패하면 null (게임 등록 자체는 계속할 수 있게)</summary>
    public async Task<byte[]?> DownloadImageAsync(string? imageId, string size, CancellationToken ct = default)
    {
        if (ImageUrl(imageId, size) is not { } url)
        {
            return null;
        }
        try
        {
            return await http.GetByteArrayAsync(url, ct);
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string endpoint, string query, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            throw new IgdbException("IGDB 접속 키가 설정되지 않았습니다.");
        }

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var token = await session.GetTokenAsync(() => RequestTokenAsync(ct), ct);
                await session.WaitTurnAsync(ct);

                using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.igdb.com/v4/{endpoint}")
                {
                    Content = new StringContent(query, Encoding.UTF8, "text/plain"),
                };
                request.Headers.Add("Client-ID", options.Value.ClientId!.Trim());
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 1)
                {
                    session.Discard(token); // 토큰이 만료·취소됐을 수 있으니 새로 받아 한 번만 더
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new IgdbException(response.StatusCode switch
                    {
                        HttpStatusCode.TooManyRequests => "IGDB 호출이 너무 잦습니다. 잠시 뒤 다시 시도하세요.",
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "IGDB가 접속 키를 거절했습니다. Client ID와 Secret을 확인하세요.",
                        _ => $"IGDB가 요청을 처리하지 못했습니다 ({(int)response.StatusCode}).",
                    });
                }
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                return await JsonSerializer.DeserializeAsync<List<T>>(body, Json, ct) ?? [];
            }
        }
        catch (JsonException ex)
        {
            throw new IgdbException("IGDB 응답을 읽지 못했습니다.", ex);
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            throw new IgdbException("IGDB에 연결하지 못했습니다. 잠시 뒤 다시 시도하세요.", ex);
        }
    }

    private async Task<(string, TimeSpan)> RequestTokenAsync(CancellationToken ct)
    {
        // 비밀값이 주소(로그)에 남지 않게 쿼리 문자열이 아니라 본문으로 보낸다
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = options.Value.ClientId!.Trim(),
            ["client_secret"] = options.Value.ClientSecret!.Trim(),
            ["grant_type"] = "client_credentials",
        });
        using var response = await http.PostAsync("https://id.twitch.tv/oauth2/token", form, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new IgdbException((int)response.StatusCode is >= 400 and < 500
                ? "Twitch가 접속 키를 거절했습니다. Client ID와 Secret을 확인하세요."
                : $"Twitch 로그인 서버가 응답하지 않습니다 ({(int)response.StatusCode}).");
        }
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        var token = await JsonSerializer.DeserializeAsync<TokenResponse>(body, Json, ct);
        return token is { AccessToken.Length: > 0 }
            ? (token.AccessToken, TimeSpan.FromSeconds(token.ExpiresIn))
            : throw new IgdbException("Twitch에서 접속 토큰을 받지 못했습니다.");
    }

    /// <summary>검색어가 쿼리 문법을 깨지 못하게 따옴표·역슬래시·별표·세미콜론·줄바꿈을 뺀다</summary>
    private static string Clean(string text)
    {
        var chars = text.Where(c => c is not ('"' or '\\' or '*' or ';') && !char.IsControl(c)).Take(100);
        return string.Concat(chars).Trim();
    }

    // 사용자가 페이지를 떠나 취소된 것은 오류로 바꾸지 않는다. HttpClient 시간 초과도 취소 예외로 온다
    private static bool IsNetwork(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex ImageIdPattern();

    private record GameRef(long Game);

    private record TokenResponse(string? AccessToken, long ExpiresIn);
}
