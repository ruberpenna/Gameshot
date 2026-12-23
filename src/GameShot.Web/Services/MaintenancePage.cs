namespace GameShot.Web.Services;

/// <summary>
/// DB를 쓸 수 없을 때(시작 작업 전, 또는 도중에 끊김) 보여 주는 점검 화면 (503).
/// DB도 레이아웃도 쓰지 않는 고정 HTML이라 언제든 나온다.
/// </summary>
public static class MaintenancePage
{
    private const string Html = """
        <!DOCTYPE html>
        <html lang="ko">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex">
        <title>점검 중 - GameShot</title>
        <style>
        body { margin: 0; min-height: 100vh; display: grid; place-items: center; background: #f6f7fb; color: #1f2937;
               font-family: "Pretendard Variable", Pretendard, "Malgun Gothic", system-ui, sans-serif; }
        main { box-sizing: border-box; width: min(440px, calc(100% - 32px)); padding: 40px 28px; text-align: center;
               background: #fff; border: 1px solid #e5e7eb; border-radius: 14px; word-break: keep-all; }
        h1 { margin: 0 0 12px; font-size: 1.4rem; color: #0f172a; }
        p { margin: 0 0 24px; line-height: 1.7; color: #6b7280; }
        a { display: inline-block; padding: 12px 24px; border-radius: 10px; background: #6d4aff; color: #fff;
            font-weight: 600; text-decoration: none; }
        a:focus-visible { outline: 3px solid #0f172a; outline-offset: 2px; }
        </style>
        </head>
        <body>
        <main>
        <h1>잠시 점검 중입니다</h1>
        <p>지금은 쇼핑몰을 이용할 수 없습니다. 잠시 뒤 다시 접속해 주세요. 방금 주문하셨다면 접속이 되면 주문 내역을 먼저 확인해 주세요.</p>
        <a href="/">다시 접속하기</a>
        </main>
        </body>
        </html>
        """;

    public static IApplicationBuilder UseMaintenancePage(this IApplicationBuilder app)
    {
        var state = app.ApplicationServices.GetRequiredService<StartupState>();
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(MaintenancePage).FullName!);

        return app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            // 상태 확인과 정적 파일(css·이미지 등 확장자가 있는 주소)은 DB 없이도 제공한다
            if (!state.IsReady && !path.StartsWithSegments("/healthz") && !Path.HasExtension(path.Value))
            {
                await WriteAsync(context);
                return;
            }

            try
            {
                await next();
            }
            catch (Exception ex) when (!context.Response.HasStarted && DbFailure.IsConnectivity(ex))
            {
                logger.LogWarning("DB에 연결할 수 없어 점검 화면을 보냅니다: {Method} {Path} - {Reason}",
                    context.Request.Method, path, DbFailure.Describe(ex));
                await WriteAsync(context);
            }
        });
    }

    private static Task WriteAsync(HttpContext context)
    {
        var response = context.Response;
        response.Clear();
        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.RetryAfter = "60";
        response.Headers.CacheControl = "no-store";
        return response.WriteAsync(Html, context.RequestAborted);
    }
}
