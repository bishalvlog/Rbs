using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Rbs.Api.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Application.Features.ErrorLogs;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.ErrorLogging;

namespace Rbs.Api.Controllers;

/// <summary>The error log screen (docs/specs/error-logging.md §7.3–7.6). There is no PUT and no DELETE.</summary>
[Route(Base + "error-logs")]
[HasPermission(Perm.ErrorView)]
public sealed class ErrorLogsController(ErrorLogService errors) : ApiController
{
    [HttpGet]
    public Task<PagedResult<ErrorLogSummaryDto>> Search([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] ErrorType[]? type,
        [FromQuery] ErrorSeverity[]? severity, [FromQuery] ErrorStatus[]? status, [FromQuery] string? module, [FromQuery] int? userId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        errors.SearchAsync(new ErrorLogQuery(from, to, type, severity, status, module, userId, search), new PageQuery(page, pageSize), ct);

    [HttpGet("{id:long}")]
    public Task<ErrorLogDto> Get(long id, CancellationToken ct) => errors.GetAsync(id, ct);

    [HttpGet("modules")]
    public Task<IReadOnlyList<string>> Modules(CancellationToken ct) => errors.ModulesAsync(ct);

    [HttpPatch("{id:long}/status"), HasPermission(Perm.ErrorManage)]
    public Task<ErrorLogDto> SetStatus(long id, ErrorStatusRequest r, CancellationToken ct) => errors.SetStatusAsync(id, r, ct);
}

public enum ClientErrorKind { PageCrash = 1, ApiCall = 2, Script = 3 }

/// <summary>A failed API call seen by the web app. Status 0 means a network error or timeout.</summary>
public sealed record ClientApiCall(string? Method, string? Endpoint, int? Status, string? CorrelationId, int? DurationMs);

public sealed record ClientErrorReport(ClientErrorKind? Kind, string? Message, string? ErrorName, string? Stack, string? PageUrl,
    string? UserMessage, ClientApiCall? Api, string? AppVersion, DateTime? OccurredAt);

public sealed record ClientErrorAccepted(string ReferenceId);

/// <summary>
/// The web app reports a page crash or a failed call (§7.2). Anonymous, so the sign-in page can report too; the user,
/// role and outlet come from the token only. 16 KB and 30 a minute per IP by default (AC19); everything is masked (AC20).
/// </summary>
[Route(Base + "client-errors")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicy)]
public sealed class ClientErrorsController(ErrorRecorder recorder, IOptions<ErrorLogOptions> options, IHostEnvironment env) : ApiController
{
    public const string RateLimitPolicy = "client-errors";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [HttpPost, Consumes("application/json"), ProducesResponseType<ClientErrorAccepted>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Report(CancellationToken ct)
    {
        var max = options.Value.ClientMaxBytes;
        if (Request.ContentLength > max) return TooLarge(max);
        var buffer = new byte[max + 1];
        var read = 0;
        while (read < buffer.Length && await Request.Body.ReadAsync(buffer.AsMemory(read), ct) is var got and > 0) read += got;
        if (read > max) return TooLarge(max);

        ClientErrorReport? r;
        try { r = JsonSerializer.Deserialize<ClientErrorReport>(buffer.AsSpan(0, read), Json); }
        catch (JsonException) { r = null; }
        var problems = new Dictionary<string, string[]>();
        if (r is null) problems["body"] = ["Send a JSON error report."];
        else
        {
            if (r.Kind is null || !Enum.IsDefined(r.Kind.Value)) problems["kind"] = ["Kind must be PageCrash, ApiCall or Script."];
            if (string.IsNullOrWhiteSpace(r.Message)) problems["message"] = ["Message is required."];
            if (r.Kind == ClientErrorKind.ApiCall && r.Api is null) problems["api"] = ["A failed call needs its details."];
        }
        if (problems.Count > 0) return ValidationProblem(new ValidationProblemDetails(problems) { Status = 400, Title = "Some fields need attention." });

        var api = r!.Kind == ClientErrorKind.ApiCall ? r.Api : null;
        var tenant = HttpErrors.TenantOf(HttpContext);
        if (api?.CorrelationId is { Length: > 0 and <= 64 } cid && await BackendReferenceAsync(tenant, cid, ct) is { } existing)
        {
            // the API saved this call already: one row only, its empty page address is filled (AC9, E7)
            recorder.Record(new ErrorEntry
            {
                TenantCode = tenant, MergeIntoReferenceId = existing, PageUrl = r.PageUrl, Source = ErrorSource.Frontend, ErrorMessage = r.Message!,
                Environment = env.EnvironmentName,
            });
            return Accepted(new ClientErrorAccepted(existing));
        }

        var serverError = api is not null && (api.Status is null or 0 || api.Status >= 500);
        var (endpoint, query) = Split(api?.Endpoint);
        var message = r.Message!;
        if (r.OccurredAt is { } at && Math.Abs((DateTime.UtcNow - at.ToUniversalTime()).TotalMinutes) > 1)
            message += $"\n(happened in the browser at {at.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC, reported later)"; // E8
        var entry = HttpErrors.Describe(HttpContext, new ErrorEntry
        {
            ErrorType = ErrorType.Frontend, Source = ErrorSource.Frontend,
            Severity = r.Kind == ClientErrorKind.PageCrash || serverError ? ErrorSeverity.Error : ErrorSeverity.Warning,
            ErrorCode = r.Kind switch { ClientErrorKind.PageCrash => "PAGE_CRASH", ClientErrorKind.ApiCall => api!.Status is null or 0 ? "NETWORK" : $"HTTP_{api.Status}", _ => "SCRIPT" },
            ErrorMessage = message, ExceptionType = r.ErrorName, StackTrace = r.Stack, PageUrl = r.PageUrl, UserMessage = r.UserMessage,
            Module = ModuleOf(endpoint ?? r.PageUrl), AppVersion = string.IsNullOrWhiteSpace(r.AppVersion) ? "web" : r.AppVersion,
        }, env) with
        {
            // the row describes the failed call, not this report
            CorrelationId = api?.CorrelationId is { Length: <= 64 } c ? c : null, HttpMethod = api?.Method?.ToUpperInvariant(), Endpoint = endpoint,
            QueryParams = query, StatusCode = api?.Status, DurationMs = api?.DurationMs, RequestBody = null, ClassName = null, MethodName = null,
        };
        recorder.Record(entry);
        return Accepted(new ClientErrorAccepted(entry.ReferenceId));
    }

    private async Task<string?> BackendReferenceAsync(string? tenant, string correlationId, CancellationToken ct)
    {
        if (recorder.RecentReference(tenant, correlationId) is { } recent) return recent;
        try
        {
            var db = HttpContext.RequestServices.GetRequiredService<IRbsDbContext>();
            return await db.ErrorLogs.AsNoTracking().Where(e => e.CorrelationId == correlationId && e.Source == ErrorSource.Backend)
                .OrderBy(e => e.ErrorLogId).Select(e => e.ReferenceId).FirstOrDefaultAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // database down: the report gets its own row (in the file)
        }
    }

    private ObjectResult TooLarge(int max) =>
        Problem($"An error report can be at most {max / 1024} KB.", statusCode: StatusCodes.Status413PayloadTooLarge, title: "Too large");

    private static (string? Path, string? Query) Split(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return (null, null);
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs)) url = abs.PathAndQuery;
        var at = url.IndexOf('?');
        var path = (at < 0 ? url : url[..at]).TrimStart('/');
        return (path, at < 0 ? null : url[(at + 1)..]);
    }

    /// <summary>"api/v1/audit-logs/3" and "/audit-logs" both give "AuditLogs", like the controller names.</summary>
    public static string? ModuleOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split('?')[0].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts is ["api", _, ..]) parts = parts[2..];
        if (parts is ["admin" or "settings", _, ..]) parts = parts[1..];
        if (parts.Count == 0) return null;
        var name = string.Concat(parts[0].Split('-').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return name.Length is > 0 and <= 50 && name.All(char.IsLetterOrDigit) ? name : null;
    }
}
