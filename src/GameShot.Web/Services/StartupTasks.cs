using System.Data.Common;
using Microsoft.Data.SqlClient;
using GameShot.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace GameShot.Web.Services;

/// <summary>
/// 시작 작업(마이그레이션·관리자 역할·개발 샘플 데이터)이 끝났는지.
/// 끝나기 전에는 점검 화면을 보여 주고, 다른 백그라운드 작업은 기다린다.
/// </summary>
public class StartupState
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsReady => _ready.Task.IsCompleted;

    /// <summary>마지막 실패 이유 (상태 확인용, 비밀값 없음)</summary>
    public string? LastError { get; set; }

    public void MarkReady() => _ready.TrySetResult();

    public Task WhenReadyAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct);
}

/// <summary>
/// 시작 작업을 앱 시작과 떼어서 돌린다. DB가 안 되면 앱을 죽이지 않고 5초→10초→…→최대 1분 간격으로 다시 시도한다.
/// (예전에는 시작 코드에서 마이그레이션이 실패하면 앱이 죽고 서비스가 재시작을 반복했다.)
/// </summary>
public class StartupTasks(
    IServiceScopeFactory scopes,
    StartupState state,
    IConfiguration config,
    IWebHostEnvironment env,
    ILogger<StartupTasks> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(5);
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                state.LastError = null;
                state.MarkReady();
                logger.LogInformation("시작 작업을 마쳤습니다 ({Attempt}번째 시도).", attempt);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                state.LastError = DbFailure.Describe(ex);
                // DB 연결 실패는 흔한 일이라 긴 스택 없이 한 줄로 남긴다
                if (DbFailure.IsConnectivity(ex))
                {
                    logger.LogWarning("시작 작업 실패 ({Attempt}번째): {Reason}. {Delay}초 뒤 다시 시도합니다.",
                        attempt, state.LastError, (int)delay.TotalSeconds);
                }
                else
                {
                    logger.LogError(ex, "시작 작업 실패 ({Attempt}번째). {Delay}초 뒤 다시 시도합니다.", attempt, (int)delay.TotalSeconds);
                }
            }

            await Task.Delay(delay, stoppingToken);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // 운영에서는 밀린 마이그레이션을 적용한다 (개발은 dotnet ef database update로 직접)
        if (config.GetValue("Database:MigrateOnStartup", false))
        {
            await db.Database.MigrateAsync(ct);
        }
        await AdminBootstrap.RunAsync(scope.ServiceProvider, config, logger);
        if (env.IsDevelopment())
        {
            await CatalogSeeder.SeedAsync(db, ct);
        }
    }
}

/// <summary>/healthz: 시작 작업이 끝났는지</summary>
public class StartupHealthCheck(StartupState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(state.IsReady
            ? HealthCheckResult.Healthy("시작 작업 완료")
            : HealthCheckResult.Unhealthy($"시작 작업 대기 중: {state.LastError ?? "진행 중"}"));
}

/// <summary>DB 연결 실패를 알아보고 짧게 설명한다</summary>
public static class DbFailure
{
    /// <summary>
    /// 심각도 20 이상(연결 끊김) 말고도 DB를 쓸 수 없는 경우: 시간 초과(-2), DB를 열 수 없음(4060),
    /// 서버 종료 중(6005)·일시 중지(17142), 로그인 실패(18456)·잠김(18486)·비밀번호 만료(18487, 18488).
    /// 잘못된 SQL이나 제약 조건 위반은 코드 버그라서 넣지 않는다.
    /// </summary>
    private static readonly HashSet<int> UnavailableNumbers = [-2, 4060, 6005, 17142, 18456, 18486, 18487, 18488];

    public static bool IsConnectivity(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException || e is SqlException sql && (sql.Class >= 20 || UnavailableNumbers.Contains(sql.Number)))
            {
                return true;
            }
        }
        return false;
    }

    public static string Describe(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException is not null && inner is not DbException)
        {
            inner = inner.InnerException;
        }
        var message = inner.Message.ReplaceLineEndings(" ");
        return message.Length > 200 ? message[..200] + "…" : message;
    }
}
