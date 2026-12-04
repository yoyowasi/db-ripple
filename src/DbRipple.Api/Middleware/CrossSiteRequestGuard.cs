using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DbRipple.Api.Middleware;

/// <summary>
/// 교차 사이트 요청(CSRF) 방어 설정. 구성 <c>DbRipple:AllowedOrigins</c>(문자열 배열)를 읽고, 없거나 비어 있으면 <see cref="DefaultOrigins"/>를 쓴다.
/// </summary>
public sealed class CrossSiteRequestGuardOptions
{
    /// <summary>기본 허용 출처: Host(5080)의 127.0.0.1·localhost·[::1]. 실행 파일 모드에서는 Host가 실제 바인딩 주소로 바꾼다.</summary>
    public static readonly string[] DefaultOrigins = ["http://127.0.0.1:5080", "http://localhost:5080", "http://[::1]:5080"];

    /// <summary>Vite 개발 서버(5273) 출처. Development에서만 허용한다(N4).</summary>
    public static readonly string[] DevelopmentOrigins = ["http://127.0.0.1:5273", "http://localhost:5273", "http://[::1]:5273"];

    /// <summary>Origin 헤더가 있을 때 허용하는 출처(스킴://호스트:포트, 끝 슬래시 없음, 대소문자 무시).</summary>
    public IReadOnlyCollection<string> AllowedOrigins { get; set; } = DefaultOrigins;

    /// <summary>실제 바인딩된 루프백 주소들의 허용 출처(127.0.0.1·localhost·[::1])를 만든다.</summary>
    public static string[] OriginsFor(IEnumerable<Uri> bound) => bound
        .SelectMany(u => new[] { $"{u.Scheme}://127.0.0.1:{u.Port}", $"{u.Scheme}://localhost:{u.Port}", $"{u.Scheme}://[::1]:{u.Port}" })
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>실제 바인딩된 주소 중 기본 주소를 고른다(IPv4 루프백 우선, IPv6 단독 바인딩이면 그대로 [::1]).</summary>
    public static string PrimaryUrl(IReadOnlyList<Uri> bound, string fallback)
    {
        if (bound.Count == 0) return fallback;
        var v4 = bound.FirstOrDefault(u => string.Equals(u.Host, "127.0.0.1", StringComparison.Ordinal));
        return (v4 ?? bound[0]).GetLeftPart(UriPartial.Authority);
    }
}

/// <summary>
/// 로컬 API(127.0.0.1:5080)를 사용자가 연 다른 웹사이트가 부르는 것(no-cors POST 등)을 막는다. <c>/api</c> 아래의 POST·PUT·PATCH·DELETE에만 적용하고 GET·HEAD·OPTIONS는 통과시킨다.
/// <list type="number">
/// <item>사용자 지정 헤더 <c>X-DbRipple-Request: 1</c>(실행 모드는 세션 요청 키, <see cref="LaunchSession"/>)이 없으면 403. 교차 출처에서 이 헤더를 붙이면 preflight가 필요한데 서버는 CORS를 허용하지 않으므로 브라우저가 막는다.</item>
/// <item><c>Origin</c> 헤더가 있으면 허용 목록에 있어야 한다. 아니면 403(<c>null</c> 출처 포함).</item>
/// <item><c>Sec-Fetch-Site</c>가 <c>cross-site</c>면 403.</item>
/// </list>
/// 403 본문은 ProblemDetails이고 원인만 짧게 적는다. 받은 헤더 값은 되돌려 쓰지 않는다.
/// <see cref="DbRippleApi.AddDbRippleApi"/>가 <see cref="IStartupFilter"/>로 파이프라인 맨 앞에 끼워, Host와 TestServer가 같은 경로를 탄다(예외 처리기보다 앞이고 모델 바인딩보다 먼저라 본문 형식과 무관하게 403).
/// </summary>
public static class CrossSiteRequestGuard
{
    /// <summary>요청 표지 헤더 이름. 웹 클라이언트는 모든 /api 요청에 붙인다.</summary>
    public const string HeaderName = "X-DbRipple-Request";

    /// <summary>요청 표지 헤더 값(개발 모드). 실행 모드에서는 같은 헤더에 세션 요청 키를 보낸다(<see cref="LaunchSession"/>).</summary>
    public const string HeaderValue = "1";

    /// <summary>구성 키(문자열 배열).</summary>
    public const string AllowedOriginsConfigKey = "DbRipple:AllowedOrigins";

    internal static IServiceCollection AddCrossSiteRequestGuard(this IServiceCollection services)
    {
        services.AddOptions<CrossSiteRequestGuardOptions>().Configure<IConfiguration, IHostEnvironment>((options, configuration, environment) =>
        {
            var configured = configuration.GetSection(AllowedOriginsConfigKey).Get<string[]>();
            options.AllowedOrigins = configured is { Length: > 0 } ? configured
                : environment.IsDevelopment() ? [.. CrossSiteRequestGuardOptions.DefaultOrigins, .. CrossSiteRequestGuardOptions.DevelopmentOrigins]
                : CrossSiteRequestGuardOptions.DefaultOrigins;
        });
        // 보안 헤더는 서비스 목록 맨 앞에 넣어 Host 필터(ConfigureWebDefaults가 먼저 등록)보다 바깥에서 돈다. 잘못된 Host의 400에도 헤더가 붙는다.
        services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, SecurityHeadersStartupFilter>());
        services.AddTransient<IStartupFilter, GuardStartupFilter>();
        return services;
    }

    /// <summary>가드를 적용해야 하는 요청인지(/api 아래의 변경 메서드).</summary>
    internal static bool IsGuarded(HttpRequest request) =>
        request.Path.StartsWithSegments("/api") && (HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method)
            || HttpMethods.IsPatch(request.Method) || HttpMethods.IsDelete(request.Method));

    /// <summary>요청을 검사해 거부 사유(응답에 쓰는 고정 문구)를 돌려준다. 통과면 null.
    /// <paramref name="markerVerified"/>: 실행 모드에서 <see cref="LaunchSession"/>이 헤더 값을 세션 요청 키로 이미 확인했다(고정 값 "1" 대신).</summary>
    internal static string? Check(HttpRequest request, IReadOnlyCollection<string> allowedOrigins, bool markerVerified = false)
    {
        if (!markerVerified && !string.Equals(request.Headers[HeaderName].ToString(), HeaderValue, StringComparison.Ordinal))
            return $"{HeaderName} 헤더가 필요합니다.";

        if (request.Headers.TryGetValue("Origin", out var origin) && origin.Count > 0
            && !allowedOrigins.Contains(origin.ToString().TrimEnd('/'), StringComparer.OrdinalIgnoreCase))
            return "허용되지 않은 출처의 요청입니다.";

        if (string.Equals(request.Headers["Sec-Fetch-Site"].ToString(), "cross-site", StringComparison.OrdinalIgnoreCase))
            return "다른 사이트에서 보낸 요청입니다.";

        return null;
    }

    sealed class SecurityHeadersStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) => { SecurityHeaders.Register(context.Response); return nextMiddleware(context); });
            next(app);
        };
    }

    // 보안 헤더 다음: 실행 토큰(켜졌을 때) → 교차 사이트 방어. 허용 출처는 요청마다 읽는다(Host가 시작 뒤 실제 주소로 바꾼다).
    sealed class GuardStartupFilter(IOptions<CrossSiteRequestGuardOptions> options) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            var session = app.ApplicationServices.GetService<LaunchSession>();
            app.Use(async (context, nextMiddleware) =>
            {
                if (session is not null && !await session.GateAsync(context)) return;
                if (IsGuarded(context.Request) && Check(context.Request, Normalize(options.Value.AllowedOrigins), markerVerified: session is not null) is { } reason)
                {
                    var problem = new ProblemDetails
                    {
                        Status = StatusCodes.Status403Forbidden,
                        Title = "교차 사이트 요청이 차단되었습니다",
                        Detail = reason,
                        Instance = context.Request.Path,
                    };
                    await TypedResults.Problem(problem).ExecuteAsync(context);
                    return;
                }
                await nextMiddleware(context);
            });
            next(app);
        };

        static string[] Normalize(IReadOnlyCollection<string> origins) =>
            origins.Select(o => o.Trim().TrimEnd('/')).Where(o => o.Length > 0).ToArray();
    }
}

/// <summary>보안 헤더(N4 계약 3절). 응답 직전에 붙여 예외 처리기가 헤더를 지운 오류 응답에도 남는다.</summary>
public static class SecurityHeaders
{
    /// <summary>Content-Security-Policy 값.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    internal static void Register(HttpResponse response) => response.OnStarting(static state =>
    {
        var headers = ((HttpResponse)state).Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XFrameOptions = "DENY";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        return Task.CompletedTask;
    }, response);
}