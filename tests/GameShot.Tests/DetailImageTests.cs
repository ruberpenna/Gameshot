using GameShot.Web.Data;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameShot.Tests;

public sealed class DetailImageTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeStorage _storage = new();
    private ApplicationDbContext _db = null!;
    private DetailImageService _service = null!;
    private int _game, _other;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = NewDb();
        await _db.Database.EnsureCreatedAsync();
        _service = new DetailImageService(_db, _storage);

        var game = new Product { Title = "게임", Slug = "game" };
        var other = new Product { Title = "다른 게임", Slug = "other" };
        foreach (var name in new[] { "a", "b", "c" })
        {
            game.Images.Add(new ProductImage { Path = name, SortOrder = game.Images.Count });
        }
        other.Images.Add(new ProductImage { Path = "z", SortOrder = 0 });
        _db.Products.AddRange(game, other);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        (_game, _other) = (game.Id, other.Id);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task 추가_삭제_순서를_한꺼번에_저장한다()
    {
        // 화면: c, 새 이미지 2번, a, 새 이미지 1번 (b는 삭제)
        var result = await Save(add: ["n0", "n1"], remove: ["b"], order: [await Id("c"), "new-1", await Id("a"), await Id("b"), "new-0"]);

        Assert.True(result.Success, result.Message);
        Assert.Equal("상세 이미지 2장 추가, 1장 삭제.", result.Message);
        Assert.Equal(["c", "n1", "a", "n0"], await Paths(_game));
        Assert.Equal([0, 1, 2, 3], await _db.ProductImages.Where(i => i.ProductId == _game).OrderBy(i => i.SortOrder).Select(i => i.SortOrder).ToListAsync());
        Assert.Equal(["b"], _storage.Deleted);
        Assert.Equal(["z"], await Paths(_other));
    }

    [Fact]
    public async Task 순서만_바꾸거나_그대로_저장해도_이미지는_그대로_있다()
    {
        Assert.Equal("", (await Save(order: [await Id("b"), await Id("c"), await Id("a")])).Message);
        Assert.Equal(["b", "c", "a"], await Paths(_game));

        // 순서를 아예 보내지 않으면(스크립트가 막힌 브라우저 등) 지금 순서를 지키고 새 이미지는 뒤에 붙인다
        await Save();
        Assert.Equal(["b", "c", "a"], await Paths(_game));
        await Save(add: ["n0", "n1"]);
        Assert.Equal(["b", "c", "a", "n0", "n1"], await Paths(_game));
        Assert.Empty(_storage.Deleted);
    }

    [Fact]
    public async Task 파일_하나라도_잘못되면_아무것도_바꾸지_않는다()
    {
        var result = await Save(add: ["n0", "bad", "n2"], remove: ["a"], order: ["new-0", await Id("c")]);

        Assert.False(result.Success);
        Assert.StartsWith("bad: ", result.Message); // 어떤 파일 때문인지
        Assert.Equal(["a", "b", "c"], await Paths(_game));
        Assert.Equal(["n0"], _storage.Deleted);     // 먼저 저장했던 새 파일만 치운다
    }

    [Fact]
    public async Task 장수_제한은_지우는_것을_빼고_센다()
    {
        string[] Names(int count) => [.. Enumerable.Range(0, count).Select(n => $"n{n}")];

        var over = await Save(add: Names(DetailImageService.MaxCount - 2));
        Assert.False(over.Success);
        Assert.Contains("20장", over.Message);
        Assert.Equal(0, _storage.SavedCount);

        Assert.True((await Save(add: Names(DetailImageService.MaxCount - 2), remove: ["a"])).Success);
        Assert.Equal(DetailImageService.MaxCount, (await Paths(_game)).Count);

        // 가득 찬 뒤에도 순서 바꾸기와 삭제는 된다
        Assert.False((await Save(add: ["one-more"])).Success);
        Assert.True((await Save(remove: ["b"])).Success);
    }

    [Fact]
    public async Task 다른_상품의_이미지나_없는_번호는_무시한다()
    {
        var foreign = await _db.ProductImages.Where(i => i.Path == "z").Select(i => i.Id).SingleAsync();

        var result = await _service.SaveAsync(_game, new DetailImageChanges([], [foreign, 9999], [$"{foreign}", "new-7", "x", "", "9999"]));

        Assert.True(result.Success, result.Message);
        Assert.Equal("", result.Message);
        Assert.Equal(["a", "b", "c"], await Paths(_game));
        Assert.Equal(["z"], await Paths(_other));
        Assert.Empty(_storage.Deleted);
    }

    [Fact]
    public async Task 화면을_연_뒤_다른_창에서_추가한_이미지는_지우지_않고_뒤에_둔다()
    {
        List<string> seen = [await Id("c"), await Id("b"), await Id("a")];
        await Save(add: ["late"]);

        Assert.True((await Save(order: seen)).Success);
        Assert.Equal(["c", "b", "a", "late"], await Paths(_game));
    }

    [Fact]
    public async Task 저장하는_사이에_이미지가_지워졌으면_알려주고_새_파일을_치운다()
    {
        // 새 파일을 저장하는 순간 다른 창이 a를 지운 상황
        _storage.OnSave = async () =>
        {
            await using var elsewhere = NewDb();
            await elsewhere.ProductImages.Where(i => i.Path == "a").ExecuteDeleteAsync();
        };

        var result = await Save(add: ["n0"], order: ["new-0", await Id("c"), await Id("b"), await Id("a")]);

        Assert.False(result.Success);
        Assert.Contains("그사이", result.Message);
        Assert.Equal(["b", "c"], await Paths(_game));
        Assert.Equal(["n0"], _storage.Deleted);

        // 화면을 다시 열어 저장하면 된다
        _storage.OnSave = null;
        Assert.True((await Save(add: ["n1"], order: ["new-0"])).Success);
        Assert.Equal(["n1", "b", "c"], await Paths(_game));
    }

    private async Task<AdminResult> Save(string[]? add = null, string[]? remove = null, List<string>? order = null)
    {
        var removed = await _db.ProductImages.Where(i => (remove ?? Array.Empty<string>()).Contains(i.Path)).Select(i => i.Id).ToListAsync();
        var result = await _service.SaveAsync(_game, new DetailImageChanges(
            [.. (add ?? []).Select(name => new ImageUpload(name, () => Stream.Null))], removed, order ?? []));
        _db.ChangeTracker.Clear(); // 다음 요청은 새 DbContext로 온다
        return result;
    }

    private async Task<string> Id(string path) =>
        (await _db.ProductImages.Where(i => i.Path == path).Select(i => i.Id).SingleAsync()).ToString();

    private Task<List<string>> Paths(int productId) =>
        _db.ProductImages.Where(i => i.ProductId == productId).OrderBy(i => i.SortOrder).Select(i => i.Path).ToListAsync();

    private ApplicationDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

    /// <summary>파일 이름을 그대로 경로로 쓰는 저장소. "bad"는 받지 않는다</summary>
    private sealed class FakeStorage : IImageStorage
    {
        public List<string> Deleted { get; } = [];
        public int SavedCount { get; private set; }
        public Func<Task>? OnSave { get; set; }

        public async Task<ImageSaveResult> SaveProductImageAsync(Stream content, string fileName, CancellationToken ct = default)
        {
            if (fileName == "bad")
            {
                return ImageSaveResult.Fail("이미지 파일이 아닙니다.");
            }
            SavedCount++;
            await (OnSave?.Invoke() ?? Task.CompletedTask);
            return ImageSaveResult.Ok(fileName);
        }

        public void Delete(string path) => Deleted.Add(path);
    }
}
