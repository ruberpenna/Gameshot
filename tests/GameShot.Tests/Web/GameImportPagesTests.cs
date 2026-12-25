using System.Net;
using GameShot.Web.Data;
using GameShot.Web.Models;
using GameShot.Web.Models.Catalog;
using GameShot.Web.Services;
using GameShot.Web.Services.Igdb;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GameShot.Tests.Web;

public sealed class GameImportPagesTests(GameShotFactory factory) : IClassFixture<GameShotFactory>
{
    private const string Page = "/admin/products/import";

    private static async Task<HttpClient> AdminClientAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient();
        var email = $"import-{Guid.NewGuid():N}@example.test";
        await client.RegisterAsync(email, "관리" + Random.Shared.Next(100_000, 999_999));
        using (var scope = app.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddToRoleAsync((await users.FindByEmailAsync(email))!, AdminBootstrap.AdminRole);
        }
        // 역할은 로그인할 때 쿠키에 담긴다
        await client.LogoutAsync();
        await client.LoginAsync(email, "gameshot123");
        return client;
    }

    [Fact]
    public async Task 관리자가_아니면_열_수_없고_키가_없으면_설정_방법을_안내한다()
    {
        var guest = await factory.CreateNoRedirectClient().GetAsync(Page);
        Assert.Equal(HttpStatusCode.Redirect, guest.StatusCode);

        var html = await (await AdminClientAsync(factory)).GetStringAsync(Page);
        Assert.Contains("IGDB 접속 키가 없습니다", html);
    }

    [Fact]
    public async Task 검색해서_가져오면_상품_수정_화면으로_가고_쇼핑몰에는_보이지_않는다()
    {
        var igdb = new FakeIgdb();
        var uploads = Directory.CreateTempSubdirectory("gameshot-import-");
        try
        {
            await using var app = factory.WithWebHostBuilder(b =>
            {
                b.UseSetting("Igdb:ClientId", "id");
                b.UseSetting("Igdb:ClientSecret", "secret");
                b.UseSetting("Storage:UploadsPath", uploads.FullName);
                b.ConfigureServices(s => s.AddHttpClient<IgdbClient>().ConfigurePrimaryHttpMessageHandler(() => igdb));
            });
            var client = await AdminClientAsync(app);
            int ps5;
            using (var scope = app.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<StartupState>().WhenReadyAsync();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var platform = new Platform { Code = "ps5", Name = "PlayStation 5" };
                db.Platforms.Add(platform);
                await db.SaveChangesAsync();
                ps5 = platform.Id;
            }

            var html = await client.GetStringAsync($"{Page}?q=elden");
            Assert.Contains("엘든 링", html);
            Assert.Contains("id=\"s-119133\"", html);

            var response = await client.SubmitFormAsync($"{Page}?q=elden", new Dictionary<string, string>
            {
                ["igdbId"] = "119133", ["platformIds"] = ps5.ToString(), ["screenshots"] = "true",
            }, Page);
            var edit = await response.TextAsync();
            Assert.Matches("^/admin/products/\\d+$", response.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.Contains("비공개로 가져왔습니다", edit);
            Assert.Contains("PS5-ELDEN-RING-NEW", edit);
            Assert.Equal(5, uploads.GetFiles("*.jpg", SearchOption.AllDirectories).Length);

            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/products/elden-ring")).StatusCode);
            Assert.Contains("가져온 상품 보기", await client.GetStringAsync($"{Page}?q=elden"));

            // 공개하면 표지에 케이스 틀이 씌워지고, 설정을 끄면 원본 이미지만 나온다
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Products.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPublished, true));
                await db.ProductVariants.ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, true).SetProperty(v => v.SalePrice, 50000));
            }
            foreach (var url in new[] { "/", "/products", "/products/elden-ring" })
            {
                Assert.Contains("class=\"game-case pf-ps\"", await client.GetStringAsync(url));
            }
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Products
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ShowCaseFrame, false));
            }
            var bare = await client.GetStringAsync("/products/elden-ring");
            Assert.DoesNotContain("data-game-case", bare.Replace("[data-game-case]", ""));
            Assert.Contains("/uploads/products/", bare);

            igdb.Offline = true;
            Assert.Contains("IGDB에 연결하지 못했습니다", await client.GetStringAsync(Page));
        }
        finally
        {
            uploads.Delete(recursive: true);
        }
    }
}
