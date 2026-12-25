using System.Net;
using System.Text.RegularExpressions;
using GameShot.Web.Data;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GameShot.Tests.Web;

/// <summary>관리자 상품 저장 폼에 상세 이미지를 함께 보내는 흐름 (실제 파일까지 확인)</summary>
public sealed class DetailImagePagesTests : IClassFixture<GameShotFactory>, IDisposable
{
    private readonly DirectoryInfo _uploads = Directory.CreateTempSubdirectory("gameshot-detail-");
    private readonly WebApplicationFactory<Program> _app;

    public DetailImagePagesTests(GameShotFactory factory) =>
        _app = factory.WithWebHostBuilder(b => b.UseSetting("Storage:UploadsPath", _uploads.FullName));

    public void Dispose()
    {
        _app.Dispose();
        _uploads.Delete(recursive: true);
    }

    [Fact]
    public async Task 등록하면서_올리고_수정에서_순서를_바꾸고_지울_수_있다()
    {
        var client = await _app.CreateAdminClientAsync();

        // 등록: 두 번째 파일을 앞에 둔다
        var created = await client.SubmitMultipartAsync("/admin/products/new",
            [.. Form("detail-a"), ("Images.Order", "new-1"), ("Images.Order", "new-0")],
            ("Images.Added", "one.png", Png(1)), ("Images.Added", "two.png", Png(2)));
        var url = created.RequestMessage!.RequestUri!.AbsolutePath;
        Assert.Matches("^/admin/products/\\d+$", url);
        var html = await created.TextAsync();
        Assert.Contains("상품을 등록했습니다. 이제 판매 옵션(SKU)을 추가하세요. 상세 이미지 2장 추가.", html);
        var before = await ImagesAsync("detail-a");
        Assert.Equal([2, 1], before.Select(i => FileOf(i)[^1]));
        Assert.Equal(before.Select(i => $"{i.Id}"), Tiles(html));
        foreach (var image in before)
        {
            Assert.Equal(FileOf(image), await client.GetByteArrayAsync(image.Path)); // 쇼핑몰에서 실제로 받아진다
        }

        // 수정: 첫 이미지를 지우고, 새 이미지를 남은 것보다 앞에 둔다
        var saved = await client.SubmitMultipartAsync(url,
            [.. Form("detail-a"), ("Images.Removed", $"{before[0].Id}"),
             ("Images.Order", $"{before[0].Id}"), ("Images.Order", "new-0"), ("Images.Order", $"{before[1].Id}")],
            ("Images.Added", "three.png", Png(3)));
        Assert.Contains("상품 정보를 저장했습니다. 상세 이미지 1장 추가, 1장 삭제.", await saved.TextAsync());
        var after = await ImagesAsync("detail-a");
        Assert.Equal([3, 1], after.Select(i => FileOf(i)[^1]));
        Assert.Equal(2, _uploads.GetFiles("*.png", SearchOption.AllDirectories).Length); // 지운 이미지는 파일도 없다

        // 쇼핑몰 상품 화면에도 이 순서로 나온다
        var shop = await client.GetStringAsync("/products/detail-a");
        Assert.Equal(after.Select(i => i.Path), Regex.Matches(shop, "src=\"(/uploads/products/[^\"]+)\" alt=\"게임 상세 이미지\"").Select(m => m.Groups[1].Value));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(after[0].Path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(before[0].Path)).StatusCode);
    }

    [Fact]
    public async Task 이미지가_아닌_파일이_섞이면_상품_정보만_저장하고_이유를_알려준다()
    {
        var client = await _app.CreateAdminClientAsync();
        var response = await client.SubmitMultipartAsync("/admin/products/new", Form("detail-b", "이름은 저장됨"),
            ("Images.Added", "ok.png", Png(1)), ("Images.Added", "문서.png", "<script>"u8.ToArray()));

        var html = WebUtility.HtmlDecode(await response.TextAsync());
        Assert.Contains("상품을 등록했습니다.", html);
        Assert.Contains("상세 이미지는 바꾸지 못했습니다. 문서.png: 이미지 파일이 아니거나", html);
        Assert.Contains("이름은 저장됨", html);
        Assert.Empty(await ImagesAsync("detail-b"));
        Assert.Empty(_uploads.GetFiles("*.png", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task 입력_오류로_다시_보여줄_때_바꾸던_순서와_삭제_표시를_지킨다()
    {
        var client = await _app.CreateAdminClientAsync();
        var url = (await client.SubmitMultipartAsync("/admin/products/new", Form("detail-c"),
            ("Images.Added", "1.png", Png(1)), ("Images.Added", "2.png", Png(2)), ("Images.Added", "3.png", Png(3))))
            .RequestMessage!.RequestUri!.AbsolutePath;
        var ids = (await ImagesAsync("detail-c")).Select(i => $"{i.Id}").ToArray();

        var response = await client.SubmitMultipartAsync(url,
            [.. Form("detail-c", title: ""), ("Images.Removed", ids[1]),
             ("Images.Order", ids[2]), ("Images.Order", ids[0]), ("Images.Order", ids[1]), ("Images.Order", "new-0")],
            ("Images.Added", "4.png", Png(4)));

        var html = WebUtility.HtmlDecode(await response.TextAsync());
        Assert.Contains("상품명을 입력하세요.", html);
        Assert.Contains("올릴 이미지 파일은 다시 골라 주세요.", html);
        Assert.Contains("data-unsaved=\"true\"", html);
        Assert.Equal([ids[2], ids[0], ids[1]], Tiles(html));
        Assert.Equal(ids[1], Regex.Match(html, "name=\"Images.Removed\" value=\"(\\d+)\"[^>]*checked").Groups[1].Value);

        // 실제로는 아무것도 바뀌지 않았다
        Assert.Equal(ids, (await ImagesAsync("detail-c")).Select(i => $"{i.Id}"));
        Assert.Equal(3, _uploads.GetFiles("*.png", SearchOption.AllDirectories).Length);
        Assert.Contains("data-unsaved=\"\"", await client.GetStringAsync(url));
    }

    [Fact]
    public async Task 등록이_거절되면_올린_파일을_남기지_않는다()
    {
        var client = await _app.CreateAdminClientAsync();
        await client.SubmitMultipartAsync("/admin/products/new", Form("detail-d"));

        var response = await client.SubmitMultipartAsync("/admin/products/new", Form("detail-d"),
            ("thumbnail", "cover.png", Png(1)), ("Images.Added", "1.png", Png(2)));

        var html = WebUtility.HtmlDecode(await response.TextAsync());
        Assert.Contains("이미 다른 상품이 쓰고 있습니다", html);
        Assert.Contains("올릴 이미지 파일은 다시 골라 주세요.", html);
        Assert.Empty(_uploads.GetFiles("*.png", SearchOption.AllDirectories));
    }

    /// <summary>목록에 있으면 그쪽이 먼저 응답하는데, 운영 앱 폴더에는 업로드 파일이 없어서 빈 그림이 된다</summary>
    [Fact]
    public void 개발_PC의_업로드_이미지는_앱_파일_목록에_들어가지_않는다()
    {
        var list = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "GameShot.Web.staticwebassets.endpoints.json"));
        Assert.Contains("\"js/admin-product.js\"", list);
        Assert.DoesNotContain("\"uploads/", list);
    }

    private static List<(string, string)> Form(string slug, string title = "게임") =>
        [("Form.Title", title), ("Form.Slug", slug), ("Form.IsPublished", "true")];

    /// <summary>끝 바이트로 어떤 파일인지 알아볼 수 있는 가짜 PNG</summary>
    private static byte[] Png(byte mark) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, mark];

    private byte[] FileOf(ProductImage image) => File.ReadAllBytes(Path.Combine(_uploads.FullName, image.Path["/uploads/".Length..]));

    private static IEnumerable<string> Tiles(string html) =>
        Regex.Matches(html, "name=\"Images.Order\" value=\"(\\d+)\"").Select(m => m.Groups[1].Value);

    private async Task<List<ProductImage>> ImagesAsync(string slug)
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ProductImages.AsNoTracking()
            .Where(i => i.Product.Slug == slug).OrderBy(i => i.SortOrder).ToListAsync();
    }
}
