using System.Net;
using GameShot.Web.Data;
using GameShot.Web.Services;
using GameShot.Web.Services.Mail;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GameShot.Tests.Web;

/// <summary>DB 서버가 꺼진 상황: 아무도 듣지 않는 포트로 실제 SQL Server 연결을 시도한다</summary>
public sealed class DbDownTests
{
    private static WebApplicationFactory<Program> Factory(Action<IServiceCollection>? services = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:DefaultConnection",
                "Server=127.0.0.1,1;Database=none;User Id=none;Password=none;Connect Timeout=1;ConnectRetryCount=0;Encrypt=false");
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IMailTransport>();
                s.AddSingleton<IMailTransport>(new FakeMailTransport());
                services?.Invoke(s);
            });
        });

    private static async Task AssertMaintenanceAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("잠시 점검 중입니다", await response.Content.ReadAsStringAsync());
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task 시작할_때_DB가_없어도_앱은_떠서_점검_화면을_보여준다()
    {
        await using var factory = Factory();
        var client = factory.CreateClient();

        await AssertMaintenanceAsync(await client.GetAsync("/"));
        await AssertMaintenanceAsync(await client.GetAsync("/Identity/Account/Login"));

        var health = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        Assert.Equal("Unhealthy", await health.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/site.css")).StatusCode);
    }

    [Fact]
    public async Task 실행_중에_DB가_끊기면_오류_화면_대신_점검_화면을_보여준다()
    {
        await using var factory = Factory();
        var client = factory.CreateClient();
        factory.Services.GetRequiredService<StartupState>().MarkReady();

        await AssertMaintenanceAsync(await client.GetAsync("/"));
        Assert.Equal("Unhealthy", await (await client.GetAsync("/healthz")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DB가_돌아오면_재시작_없이_정상으로_돌아온다()
    {
        var file = Path.Combine(Path.GetTempPath(), $"gameshot-test-{Guid.NewGuid():N}.db");
        try
        {
            await using (var factory = Factory(s =>
            {
                s.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                s.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                // 파일이 없으면 만들지 않고 실패한다
                s.AddDbContext<ApplicationDbContext>(o => o.UseSqlite($"Data Source={file};Mode=ReadWrite;Pooling=False"));
            }))
            {
                var client = factory.CreateClient();
                await AssertMaintenanceAsync(await client.GetAsync("/"));

                await using (var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlite($"Data Source={file};Pooling=False").Options))
                {
                    await db.Database.EnsureCreatedAsync();
                }

                await factory.Services.GetRequiredService<StartupState>().WhenReadyAsync().WaitAsync(TimeSpan.FromSeconds(40));
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
                Assert.Equal("Healthy", await client.GetStringAsync("/healthz"));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task 잘못된_SQL은_연결_실패로_보지_않는다()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM 없는표";
        var ex = await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteReaderAsync());

        Assert.False(DbFailure.IsConnectivity(ex));
        Assert.False(DbFailure.IsConnectivity(new DbUpdateException("제약 조건 위반", ex)));
        Assert.True(DbFailure.IsConnectivity(new CommitUnknownException(new TimeoutException())));
    }
}
