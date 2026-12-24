using System.Net;
using System.Text;

namespace GameShot.Tests;

/// <summary>Twitch 로그인·IGDB·이미지 서버를 흉내 내는 HTTP 처리기. 받은 요청을 기억한다.</summary>
public sealed class FakeIgdb : HttpMessageHandler
{
    public const string EldenRing = """
        {"id":119133,"name":"Elden Ring","slug":"elden-ring","summary":"An action RPG.","platforms":[6,48,49,167,169],"genres":[12,31],
         "cover":{"id":1,"image_id":"co4jni"},
         "screenshots":[{"id":1,"image_id":"sc1"},{"id":2,"image_id":"sc2"},{"id":3,"image_id":"sc3"},{"id":4,"image_id":"sc4"},{"id":5,"image_id":"sc5"}],
         "involved_companies":[{"id":1,"developer":true,"publisher":false,"company":{"id":1,"name":"FromSoftware"}},{"id":2,"developer":false,"publisher":true,"company":{"id":2,"name":"Bandai Namco"}}],
         "release_dates":[
           {"id":1,"platform":167,"date":1645574400,"date_format":0,"human":"Feb 23, 2022","release_region":{"id":1,"region":"japan"}},
           {"id":2,"platform":167,"date":1645747200,"date_format":0,"human":"Feb 25, 2022","release_region":{"id":9,"region":"korea"}},
           {"id":3,"platform":6,"date":1640995200,"date_format":0,"human":"Jan 01, 2022","release_region":{"id":8,"region":"worldwide"}}],
         "game_localizations":[{"id":1,"name":"エルデンリング","region":{"id":3,"name":"Japan","identifier":"ja-JP"}},{"id":2,"name":"엘든 링","region":{"id":2,"name":"Korea","identifier":"ko-KR"}}]}
        """;

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0];

    public List<(string Url, string Body)> Requests { get; } = [];
    public string Games { get; set; } = $"[{EldenRing}]";
    public string LocalNames { get; set; } = """[{"id":2,"game":119133}]""";
    public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;
    public Queue<HttpStatusCode> ApiFailures { get; } = [];
    public bool ImagesFail { get; set; }
    public bool Offline { get; set; }

    public int Count(string part) => Requests.Count(r => r.Url.Contains(part));
    public string LastQuery => Requests.Last(r => r.Url.EndsWith("/games")).Body;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        lock (Requests)
        {
            Requests.Add((url, request.Content?.ReadAsStringAsync(ct).Result ?? ""));
        }
        if (Offline)
        {
            throw new HttpRequestException("연결 실패 (테스트)");
        }
        if (url.StartsWith("https://id.twitch.tv/"))
        {
            return Reply(TokenStatus, $$"""{"access_token":"token-{{Count("twitch")}}","expires_in":3600,"token_type":"bearer"}""");
        }
        if (url.StartsWith("https://images.igdb.com/"))
        {
            return ImagesFail
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) };
        }
        await Task.Yield();
        if (ApiFailures.TryDequeue(out var failure))
        {
            return Reply(failure, "{}");
        }
        return Reply(HttpStatusCode.OK, url.EndsWith("/games") ? Games : url.EndsWith("/game_localizations") ? LocalNames : "[]");
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
