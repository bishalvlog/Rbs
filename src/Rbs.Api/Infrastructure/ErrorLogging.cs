using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Rbs.Application.Abstractions;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.ErrorLogging;
using Rbs.Infrastructure.Security;
using Rbs.Infrastructure.Tenancy;
using Serilog.Core;
using Serilog.Events;

namespace Rbs.Api.Infrastructure;

/// <summary>
/// What one request has seen go wrong, kept in HttpContext.Items. The exception handler puts its exception here and the
/// Problem Details writer its text; <see cref="ErrorCaptureMiddleware"/> turns it into rows when the request ends, so one
/// failure seen by several layers is one row (AC9, E6).
/// </summary>
public sealed class RequestErrorScope
{
    private const string Key = "Rbs.ErrorScope";
    private string? _reference;

    /// <summary>The reference of this request's error row, created the first time an error response asks for it.</summary>
    public string ReferenceId => _reference ??= ErrorReference.New();
    public bool HasReference => _reference is not null;

    public Exception? Exception { get; set; }
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? FieldErrors { get; set; }
    /// <summary>Warnings and errors the app's code logged during the request (caught and handled there, AC8).</summary>
    public List<(ErrorEntry Entry, Exception? Exception)> Logged { get; } = [];

    public static RequestErrorScope? Of(HttpContext? http) => http?.Items[Key] as RequestErrorScope;
    public static RequestErrorScope Start(HttpContext http) => (RequestErrorScope)(http.Items[Key] = new RequestErrorScope());
}

/// <summary>Builds error entries from a request: route, user, client, timing, masked query and body are filled by the recorder.</summary>
public static class HttpErrors
{
    public const int MaxBodyBytes = 4096;

    public static ErrorEntry Describe(HttpContext http, ErrorEntry entry, IHostEnvironment env)
    {
        var endpoint = http.GetEndpoint() ?? http.Features.Get<IExceptionHandlerFeature>()?.Endpoint;
        var action = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? http.Features.Get<IExceptionHandlerFeature>()?.Path ?? http.Request.Path.Value;
        var user = http.User;
        int? userId = int.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub), out var uid) ? uid : null;
        int? outletId = null;
        if (userId is not null)
        {
            try { outletId = http.RequestServices.GetService<ICurrentUser>()?.OutletId; }
            catch (Exception) { /* outlet unknown */ }
        }
        return entry with
        {
            TenantCode = entry.TenantCode ?? TenantOf(http),
            CorrelationId = http.TraceIdentifier,
            HttpMethod = http.Request.Method,
            Endpoint = route?.TrimStart('/'),
            QueryParams = http.Request.QueryString.HasValue ? http.Request.QueryString.Value : null,
            Module = entry.Module ?? action?.ControllerName ?? (http.Request.Path.StartsWithSegments("/hubs") ? "Realtime" : null),
            ClassName = entry.ClassName ?? (action is null ? null : action.ControllerName + "Controller"),
            MethodName = entry.MethodName ?? action?.ActionName,
            UserId = entry.UserId ?? userId,
            OutletId = entry.OutletId ?? outletId,
            IpAddress = http.Connection.RemoteIpAddress?.ToString(),
            UserAgent = http.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null,
            Environment = env.EnvironmentName,
            AppVersion = entry.AppVersion ?? ErrorRecorder.AppVersion,
        };
    }

    /// <summary>The client this request works for, when known (E4: unknown clients go to the file only).</summary>
    public static string? TenantOf(HttpContext http)
    {
        var store = http.RequestServices.GetRequiredService<TenantStore>();
        if (!store.IsMulti) return TenancyOptions.DefaultTenantCode;
        return http.RequestServices.GetService<TenantContext>()?.Current?.Code ?? http.User.FindFirstValue(RbsClaims.Tenant);
    }

    /// <summary>An exception as an entry: type, message, inner chain, stack and the failing class and method.</summary>
    public static ErrorEntry FromException(Exception ex, ErrorKind kind)
    {
        var (cls, method) = ErrorClassifier.AppFrame(ex);
        var module = ErrorClassifier.ModuleOf(cls);
        return new ErrorEntry
        {
            ErrorType = kind.Type == ErrorType.Api && ErrorClassifier.IsExternalModule(module) ? ErrorType.External : kind.Type,
            Severity = kind.Severity, ErrorCode = kind.Code, Module = module,
            ErrorMessage = ex.Message, ExceptionType = ex.GetType().FullName, InnerException = ErrorClassifier.InnerChain(ex),
            StackTrace = ex.StackTrace, ClassName = cls, MethodName = method,
        };
    }

    public static async Task<string?> ReadBodyAsync(HttpContext http)
    {
        var request = http.Request;
        if (request.ContentLength is 0 || HttpMethods.IsGet(request.Method) || HttpMethods.IsDelete(request.Method) && request.ContentLength is null) return null;
        var type = request.ContentType ?? "";
        if (!type.Contains("json", StringComparison.OrdinalIgnoreCase))
            return request.ContentLength is { } n and > 0 ? $"[binary {n} bytes]" : null; // uploads: size only (AC14)
        if (!request.Body.CanSeek) return null;
        try
        {
            request.Body.Position = 0;
            var buffer = new byte[MaxBodyBytes + 1];
            var read = 0;
            while (read < buffer.Length && await request.Body.ReadAsync(buffer.AsMemory(read)) is var got and > 0) read += got;
            var text = Encoding.UTF8.GetString(buffer, 0, Math.Min(read, MaxBodyBytes * 4));
            // masked as a whole document when it is complete JSON; a cut body is masked as text by the recorder
            return read > MaxBodyBytes ? text[..Math.Min(text.Length, MaxBodyBytes)] + SecretMasker.Truncated : text;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Saves each failed /api, /hubs and readiness request once, after the response is final (AC1–AC3, AC9): with the
/// exception the handler saw, or the status alone (model binding, client checks, rate limits). It also saves what the
/// app's code logged as warnings and errors during the request (AC8). Nothing here can fail the request.
/// </summary>
public sealed class ErrorCaptureMiddleware(RequestDelegate next, IErrorRecorder recorder, IOptions<ErrorLogOptions> options, IHostEnvironment env)
{
    public const string ClientErrorsPath = "/api/v1/client-errors";

    public async Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path;
        var watched = (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health/ready"))
                      && !path.StartsWithSegments(ClientErrorsPath); // rejected web app reports are not saved (AC19)
        if (!watched)
        {
            await next(http);
            return;
        }
        var scope = RequestErrorScope.Start(http);
        if (http.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true && http.Request.ContentLength is null or <= 1_000_000)
            http.Request.EnableBuffering(bufferThreshold: 64 * 1024);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(http);
        }
        catch (Exception ex)
        {
            // the handler could not answer (response already started): still save it
            scope.Exception ??= ex;
            await SaveAsync(http, scope, http.Response.HasStarted ? http.Response.StatusCode : 500, started);
            throw;
        }
        await SaveAsync(http, scope, http.Response.StatusCode, started);
    }

    private async Task SaveAsync(HttpContext http, RequestErrorScope scope, int status, long started)
    {
        try
        {
            var duration = (int)Math.Min(int.MaxValue, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            var primary = scope.Exception;
            string? body = null;
            if (Failed(http, scope, status))
            {
                var kind = primary is not null ? ErrorClassifier.Classify(primary, status)
                    : http.Request.Path.StartsWithSegments("/health/ready") ? new ErrorKind(ErrorType.Database, ErrorSeverity.Critical, "HEALTH")
                    : ErrorClassifier.FromStatus(status);
                if (kind.Severity != ErrorSeverity.Info || options.Value.SaveInfo)
                {
                    body = await HttpErrors.ReadBodyAsync(http);
                    var entry = primary is not null ? HttpErrors.FromException(primary, kind)
                        : new ErrorEntry
                        {
                            ErrorType = kind.Type, Severity = kind.Severity, ErrorCode = kind.Code,
                            ErrorMessage = http.Request.Path.StartsWithSegments("/health/ready") ? "The readiness check failed: the database is not reachable."
                                : $"HTTP {status} {scope.Title}{(scope.Detail is null ? "" : ": " + scope.Detail)}{(scope.FieldErrors is null ? "" : " " + scope.FieldErrors)}",
                        };
                    entry = HttpErrors.Describe(http, entry with
                    {
                        ReferenceId = scope.ReferenceId, StatusCode = status, DurationMs = duration, RequestBody = body,
                        UserMessage = UserMessage(scope),
                    }, env);
                    if (primary is not null) ErrorCapture.Mark(primary, entry.ReferenceId);
                    recorder.Record(entry);
                }
            }
            foreach (var (logged, ex) in scope.Logged)
            {
                if (ex is not null && primary is not null && ErrorCapture.Related(ex, primary)) continue; // same failure as the response
                body ??= await HttpErrors.ReadBodyAsync(http);
                var entry = HttpErrors.Describe(http, logged with { StatusCode = status, DurationMs = duration, RequestBody = body }, env);
                if (ex is not null) ErrorCapture.Mark(ex, entry.ReferenceId);
                recorder.Record(entry);
            }
        }
        catch (Exception)
        {
            // never let logging change the response (E1)
        }
    }

    private static bool Failed(HttpContext http, RequestErrorScope scope, int status)
    {
        if (status < 400 || status == 499 || http.RequestAborted.IsCancellationRequested && scope.Exception is OperationCanceledException) return false;
        // a missing or expired access token is the normal start of a token refresh, not an error
        if (status == 401 && scope.Exception is null) return false;
        return true;
    }

    private static string? UserMessage(RequestErrorScope scope) =>
        scope.Title is null ? null : scope.Detail is null ? scope.Title : $"{scope.Title}. {scope.Detail}";

    /// <summary>Adds referenceId to every error response and remembers what the user was shown (AC10, AC12).</summary>
    public static void Customize(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        problem.Extensions.TryAdd("correlationId", context.HttpContext.TraceIdentifier);
        var status = problem.Status ?? context.HttpContext.Response.StatusCode;
        if (status < 400 || status == 499 || RequestErrorScope.Of(context.HttpContext) is not { } scope) return;
        if (status == 401 && scope.Exception is null) return; // not saved, so no reference (see Failed)
        problem.Extensions["referenceId"] = scope.ReferenceId;
        scope.Title ??= problem.Title;
        scope.Detail ??= problem.Detail;
        if (problem is ValidationProblemDetails v && v.Errors.Count > 0) scope.FieldErrors ??= JsonSerializer.Serialize(v.Errors);
    }
}

/// <summary>
/// Passes the app's own warnings and errors to the error log (AC5, AC6, AC8): in a request they join the request's scope;
/// in background work (KOT printing, no-shows, jobs) they are saved straight away for the client named in the log line.
/// </summary>
public sealed class ErrorLogSink(IServiceProvider services) : ILogEventSink
{
    private static readonly string[] Skipped =
    [
        "Rbs.Infrastructure.ErrorLogging", // the error log's own trouble: console only, or it would loop (E1)
        "Rbs.Infrastructure.Persistence.DbInitializer", // start-up notices such as the first admin password
    ];

    public void Emit(LogEvent e)
    {
        try
        {
            if (e.Level < LogEventLevel.Warning) return;
            var category = (e.Properties.GetValueOrDefault("SourceContext") as ScalarValue)?.Value as string ?? "";
            var hosting = category.StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal);
            if (!(category.StartsWith("Rbs.", StringComparison.Ordinal) || hosting) || Skipped.Any(s => category.StartsWith(s, StringComparison.Ordinal))) return;
            if (e.Exception is not null && ErrorCapture.Find(e.Exception) is not null) return; // saved already (E6)

            var className = category[(category.LastIndexOf('.') + 1)..];
            var module = ErrorClassifier.ModuleOf(className);
            var severity = e.Level switch { LogEventLevel.Warning => ErrorSeverity.Warning, LogEventLevel.Error => ErrorSeverity.Error, _ => ErrorSeverity.Critical };
            var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
            var scope = RequestErrorScope.Of(http);
            var kind = e.Exception is null ? null : ErrorClassifier.Classify(e.Exception);
            var type = kind?.Type is ErrorType.Database ? ErrorType.Database
                : ErrorClassifier.IsExternalModule(module) || kind?.Type == ErrorType.External ? ErrorType.External
                : scope is null ? ErrorType.Job : ErrorType.Api;
            var (cls, method) = e.Exception is null ? (null, null) : ErrorClassifier.AppFrame(e.Exception);
            var entry = new ErrorEntry
            {
                ErrorType = type, Severity = hosting ? ErrorSeverity.Critical : severity,
                ErrorCode = kind?.Type is ErrorType.Database ? kind.Code : null, Module = module ?? ErrorClassifier.ModuleOf(cls),
                ErrorMessage = Render(e), ExceptionType = e.Exception?.GetType().FullName,
                InnerException = e.Exception is null ? null : ErrorClassifier.InnerChain(e.Exception), StackTrace = e.Exception?.StackTrace,
                ClassName = cls ?? className, MethodName = method,
                TenantCode = (e.Properties.GetValueOrDefault("Tenant") as ScalarValue)?.Value as string,
                CreatedAt = e.Timestamp.UtcDateTime,
            };
            if (scope is not null)
            {
                lock (scope.Logged) scope.Logged.Add((entry, e.Exception));
                return;
            }
            var store = services.GetRequiredService<TenantStore>();
            entry = entry with
            {
                TenantCode = store.IsMulti ? entry.TenantCode : TenancyOptions.DefaultTenantCode,
                Environment = services.GetRequiredService<IHostEnvironment>().EnvironmentName, AppVersion = ErrorRecorder.AppVersion,
            };
            if (e.Exception is not null) ErrorCapture.Mark(e.Exception, entry.ReferenceId);
            services.GetRequiredService<IErrorRecorder>().Record(entry);
        }
        catch (Exception)
        {
            // a log sink must never throw
        }
    }

    /// <summary>The message with the values of sensitive properties ({Password}, {Token}...) replaced, before any other masking.</summary>
    private static string Render(LogEvent e)
    {
        var sb = new StringWriter();
        foreach (var token in e.MessageTemplate.Tokens)
        {
            if (token is Serilog.Parsing.PropertyToken p && SecretMasker.IsSensitiveName(p.PropertyName)) sb.Write(SecretMasker.Mask);
            else token.Render(e.Properties, sb);
        }
        return sb.ToString();
    }
}

/// <summary>Saves failures of SignalR hub methods as API errors with the hub and method (E16).</summary>
public sealed class ErrorLogHubFilter(IErrorRecorder recorder, IHostEnvironment env) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(context);
        }
        catch (Exception ex) when (ex is not HubException && ErrorCapture.Find(ex) is null && Record(context, ex))
        {
            throw; // never reached: Record returns false so the exception keeps its stack
        }
    }

    private bool Record(HubInvocationContext context, Exception ex)
    {
        try
        {
            var http = context.Context.GetHttpContext();
            var entry = HttpErrors.FromException(ex, ErrorClassifier.Classify(ex)) with
            {
                Module = "Realtime", Endpoint = http?.Request.Path.Value?.TrimStart('/'), MethodName = context.HubMethodName,
                ClassName = context.Hub.GetType().Name, CorrelationId = http?.TraceIdentifier,
                UserId = int.TryParse(context.Context.User?.FindFirstValue(JwtRegisteredClaimNames.Sub), out var uid) ? uid : null,
                TenantCode = http is null ? context.Context.User?.FindFirstValue(RbsClaims.Tenant) : HttpErrors.TenantOf(http),
                IpAddress = http?.Connection.RemoteIpAddress?.ToString(), UserAgent = http?.Request.Headers.UserAgent.ToString(),
                Environment = env.EnvironmentName, AppVersion = ErrorRecorder.AppVersion,
            };
            ErrorCapture.Mark(ex, entry.ReferenceId);
            recorder.Record(entry);
        }
        catch (Exception)
        {
            // never hide the hub's own error
        }
        return false;
    }
}

/// <summary>
/// The Hangfire dashboard is only for signed-in users with error.manage, in every environment (AC33). The web app opens it
/// with ?access_token=...; the token is then kept in an HttpOnly cookie limited to /hangfire for the dashboard's own requests.
/// </summary>
public sealed class HangfireDashboardAuthorization : Hangfire.Dashboard.IDashboardAsyncAuthorizationFilter
{
    public const string Path = "/hangfire";
    public const string Cookie = "rbs_hangfire";

    public async Task<bool> AuthorizeAsync(Hangfire.Dashboard.DashboardContext context)
    {
        var http = ((Hangfire.Dashboard.AspNetCoreDashboardContext)context).HttpContext;
        if (http.User.Identity?.IsAuthenticated != true) return false;
        if (!await http.RequestServices.GetRequiredService<Rbs.Application.Common.PermissionService>().HasAsync(Rbs.Application.Common.Perm.ErrorManage, http.RequestAborted))
            return false;
        if (http.Request.Query["access_token"].FirstOrDefault() is { Length: > 0 } token)
            http.Response.Cookies.Append(Cookie, token, new CookieOptions
            {
                HttpOnly = true, Path = Path, SameSite = SameSiteMode.Strict, Secure = http.Request.IsHttps, MaxAge = TimeSpan.FromMinutes(15),
            });
        return true;
    }
}
