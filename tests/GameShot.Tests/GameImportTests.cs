using System.Net;
using GameShot.Web.Data;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;
using GameShot.Web.Services.Igdb;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GameShot.Tests;

public sealed class GameImportTests : IAsyncLifetime
{
    private const long EldenRing = 119133;

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeIgdb _igdb = new();
    private readonly TestClock _clock = new();
    private readonly FakeImages _images = new();
    private ApplicationDbContext _db = null!;
    private IgdbClient _client = null!;
    private GameImportService _import = null!;
    private int _ps5, _ps4, _switch;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        var platforms = new[] { "ps5", "ps4", "switch" }.Select((c, i) => new Platform { Code = c, Name = c.ToUpperInvariant(), SortOrder = i }).ToArray();
        _db.Platforms.AddRange(platforms);
        _db.Genres.AddRange(new Genre { Name = "RPG" }, new Genre { Name = "어드벤처" });
        await _db.SaveChangesAsync();
        (_ps5, _ps4, _switch) = (platforms[0].Id, platforms[1].Id, platforms[2].Id);
        _db.ChangeTracker.Clear();

        _client = Client(new IgdbOptions { ClientId = "id", ClientSecret = "secret" });
        _import = new GameImportService(_db, _client, _images);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private IgdbClient Client(IgdbOptions options) =>
        new(new HttpClient(_igdb), Options.Create(options), new IgdbSession(_clock) { Spacing = TimeSpan.Zero }, _clock);

    [Fact]
    public async Task 가져온_게임은_비공개이고_옵션은_판매중지_0원으로_만들어진다()
    {
        var result = await _import.ImportAsync(EldenRing, [_ps5, _ps4], withScreenshots: true);

        Assert.True(result.Success, result.Message);
        var p = await _db.Products.AsNoTracking().Include(x => x.Variants).Include(x => x.Images).Include(x => x.Genre).SingleAsync();
        Assert.Equal(("엘든 링", "elden-ring", "Bandai Namco", "RPG"), (p.Title, p.Slug, p.Publisher, p.Genre!.Name));
        Assert.Equal(new DateOnly(2022, 2, 25), p.ReleaseDate); // 더 이른 일본이 아니라 한국 발매일
        Assert.False(p.IsPublished);
        Assert.Equal(EldenRing, p.IgdbId);
        Assert.NotNull(p.ThumbnailPath);
        Assert.True(p.ShowCaseFrame);
        Assert.Equal(GameImportService.MaxScreenshots, p.Images.Count);
        Assert.Equal(["PS4-ELDEN-RING-NEW", "PS5-ELDEN-RING-NEW"], p.Variants.Select(v => v.Sku).Order());
        Assert.All(p.Variants, v => Assert.Equal((false, 0, 0), (v.IsActive, v.SalePrice, v.Stock)));

        // 가격 없이는 판매중으로 켤 수 없다
        var admin = new ProductAdminService(_db);
        var form = VariantForm.From(p.Variants.First());
        form.IsActive = true;
        Assert.False((await admin.UpdateVariantAsync(p.Variants.First().Id, form)).Success);
        form.ListPrice = form.SalePrice = 50000;
        Assert.True((await admin.UpdateVariantAsync(p.Variants.First().Id, form)).Success);
    }

    [Fact]
    public async Task 한국판_표지가_있으면_먼저_쓴다()
    {
        _igdb.Games = """[{"id":8,"name":"Zelda","slug":"zelda","platforms":[130],"cover":{"id":1,"image_id":"cobase"},"game_localizations":[{"id":1,"region":{"id":3,"name":"Japan"},"cover":{"id":2,"image_id":"cojp"}},{"id":2,"region":{"id":2,"name":"Korea"},"cover":{"id":3,"image_id":"cokr"}}]}]""";

        Assert.Contains("/cokr.jpg", Assert.Single(await _import.SearchAsync("zelda", null)).CoverUrl);
        Assert.True((await _import.ImportAsync(8, [_switch], false)).Success);

        Assert.Equal(1, _igdb.Count("/cokr.jpg"));
        Assert.Equal(0, _igdb.Count("/cobase.jpg"));
        Assert.Equal(0, _igdb.Count("/cojp.jpg"));
    }

    [Fact]
    public async Task 같은_게임은_두_번_가져오지_않고_목록에_표시한다()
    {
        Assert.Null(Assert.Single(await _import.SearchAsync("elden", null)).ProductId);
        var id = (await _import.ImportAsync(EldenRing, [_ps5], false)).Id;

        Assert.False((await _import.ImportAsync(EldenRing, [_ps5], false)).Success);
        Assert.Equal(1, await _db.Products.CountAsync());
        Assert.Equal(id, Assert.Single(await _import.SearchAsync("elden", null)).ProductId);

        // 화면 검사를 지나쳐 동시에 들어와도 DB가 막는다
        _db.Products.Add(new Product { Title = "x", Slug = "x", IgdbId = EldenRing });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task 식별자와_SKU가_겹치면_다른_이름을_쓰고_같은_제목을_알려준다()
    {
        var old = new Product { Title = "엘든 링", Slug = "elden-ring" };
        old.Variants.Add(new ProductVariant { PlatformId = _ps5, Sku = $"PS5-ELDEN-RING-{EldenRing}-NEW" });
        _db.Products.Add(old);
        await _db.SaveChangesAsync();

        Assert.True(Assert.Single(await _import.SearchAsync("elden", null)).SameTitle);
        var id = (await _import.ImportAsync(EldenRing, [_ps5], false)).Id;

        var p = await _db.Products.AsNoTracking().Include(x => x.Variants).SingleAsync(x => x.Id == id);
        Assert.Equal($"elden-ring-{EldenRing}", p.Slug);
        Assert.Equal($"PS5-ELDEN-RING-{EldenRing}-NEW-2", Assert.Single(p.Variants).Sku);
    }

    [Fact]
    public async Task 나오지_않은_플랫폼만_고르면_등록하지_않는다()
    {
        Assert.False((await _import.ImportAsync(EldenRing, [_switch], false)).Success);
        Assert.False((await _import.ImportAsync(EldenRing, [], false)).Success);
        _igdb.Games = "[]";
        Assert.False((await _import.ImportAsync(1, [_ps5], false)).Success);
        Assert.Equal(0, await _db.Products.CountAsync());
    }

    [Fact]
    public async Task 정보가_거의_없어도_등록되고_이미지가_실패하면_알려준다()
    {
        _igdb.ImagesFail = true;
        _igdb.Games = """[{"id":7,"name":"ゼルダ","slug":"--1","platforms":[167],"cover":{"id":1,"image_id":"co1"},"release_dates":[{"id":1,"platform":167,"date":1798675200,"date_format":2,"human":"2026"}]}]""";

        Assert.Equal("2026", Assert.Single(await _import.SearchAsync("zelda", null)).ReleaseText);
        var result = await _import.ImportAsync(7, [_ps5], true);

        Assert.True(result.Success, result.Message);
        Assert.Contains("표지 이미지는 받지 못했으니", result.Message);
        var p = await _db.Products.AsNoTracking().SingleAsync();
        Assert.Equal(("ゼルダ", "1", null, null), (p.Title, p.Slug, p.ThumbnailPath, p.ReleaseDate)); // 연도만 아는 날짜는 쓰지 않는다
    }

    [Fact]
    public async Task 한글_검색은_지역_제목에서_먼저_찾고_검색어가_쿼리를_깨지_못한다()
    {
        Assert.Single(await _import.SearchAsync("엘든", "ps5"));
        Assert.Contains("where name ~ *\"엘든\"*", _igdb.Requests.Single(r => r.Url.EndsWith("/game_localizations")).Body);
        Assert.Contains("where id = (119133)", _igdb.LastQuery);
        Assert.Contains("platforms = (167)", _igdb.LastQuery);

        await _import.SearchAsync("a\"; fields *; where id = 1;\n", null);
        Assert.StartsWith("search \"a fields  where id = 1\";", _igdb.LastQuery);

        // 한글 제목이 없으면 게임 조회까지 가지 않는다
        _igdb.LocalNames = "[]";
        var before = _igdb.Count("/games");
        Assert.Empty(await _import.SearchAsync("없는게임", null));
        Assert.Equal(before, _igdb.Count("/games"));
    }

    [Fact]
    public async Task 토큰은_다시_쓰고_거절당하거나_만료되면_새로_받는다()
    {
        await _client.GetAsync(1);
        await _client.GetAsync(1);
        Assert.Equal(1, _igdb.Count("twitch"));
        Assert.DoesNotContain("secret", _igdb.Requests[0].Url); // 비밀값은 주소에 넣지 않는다

        _igdb.ApiFailures.Enqueue(HttpStatusCode.Unauthorized);
        Assert.NotNull(await _client.GetAsync(1));
        Assert.Equal(2, _igdb.Count("twitch"));

        _clock.Advance(TimeSpan.FromHours(1));
        await _client.GetAsync(1);
        Assert.Equal(3, _igdb.Count("twitch"));
    }

    [Fact]
    public async Task 실패는_관리자가_읽을_수_있는_오류로_바뀐다()
    {
        await Assert.ThrowsAsync<IgdbException>(() => Client(new IgdbOptions()).GetAsync(1));

        _igdb.TokenStatus = HttpStatusCode.Forbidden;
        Assert.Contains("Secret", (await Assert.ThrowsAsync<IgdbException>(() => _client.GetAsync(1))).Message);

        _igdb.TokenStatus = HttpStatusCode.OK;
        _igdb.ApiFailures.Enqueue(HttpStatusCode.TooManyRequests);
        Assert.Contains("잦습니다", (await Assert.ThrowsAsync<IgdbException>(() => _client.GetAsync(1))).Message);

        _igdb.Offline = true;
        Assert.Contains("연결하지 못했습니다", (await Assert.ThrowsAsync<IgdbException>(() => _client.GetAsync(1))).Message);
    }

    [Fact]
    public async Task 호출은_간격을_두고_나간다()
    {
        var session = new IgdbSession(_clock) { Spacing = TimeSpan.FromMilliseconds(100) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => session.WaitTurnAsync(default)));
        Assert.True(watch.ElapsedMilliseconds >= 250, $"{watch.ElapsedMilliseconds}ms");
    }

    private sealed class FakeImages : IImageStorage
    {
        private int _count;

        public Task<ImageSaveResult> SaveProductImageAsync(Stream content, string fileName, CancellationToken ct = default) =>
            Task.FromResult(ImageSaveResult.Ok($"/uploads/{++_count}.jpg"));

        public void Delete(string path) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("[9,31]", "어드벤처")]      // 젤다의 전설 꿈꾸는 섬
    [InlineData("[5,10,31]", "슈팅")]       // GTA
    [InlineData("[10,13,14]", "레이싱")]    // 그란 투리스모 7
    [InlineData("[13,14]", "스포츠")]
    [InlineData("[9,33]", "퍼즐")]          // 테트리스 99
    [InlineData("[13]", null)]
    public void 장르가_여러_개면_쇼핑몰_분류에_맞는_것을_고른다(string genres, string? expected)
    {
        var game = System.Text.Json.JsonSerializer.Deserialize<IgdbGame>(
            $$"""{"id":1,"name":"x","genres":{{genres}}}""",
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower })!;
        Assert.Equal(expected, IgdbCatalog.GenreName(game));
    }
}
