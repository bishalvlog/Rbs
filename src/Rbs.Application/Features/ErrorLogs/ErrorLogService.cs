using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.ErrorLogs;

public sealed record ErrorLogSummaryDto(long ErrorLogId, string ReferenceId, DateTime CreatedAt, ErrorType ErrorType, ErrorSeverity Severity,
    ErrorStatus Status, ErrorSource Source, string? Module, int? StatusCode, string? HttpMethod, string? Endpoint, string ErrorMessage,
    int? UserId, string? UserName, string? UserRole, int? OutletId);

public sealed record ErrorLogDto(long ErrorLogId, string ReferenceId, string? CorrelationId, ErrorType ErrorType, ErrorSeverity Severity,
    string? ErrorCode, ErrorSource Source, string? Fingerprint, string? UserMessage, string ErrorMessage, string? ExceptionType, string? InnerException,
    string? StackTrace, string? Module, string? ClassName, string? MethodName, string? PageUrl, string? HttpMethod, string? Endpoint, int? StatusCode,
    string? QueryParams, string? RequestBody, int? DurationMs, int? UserId, string? UserName, string? UserRole, int? OutletId, string? IpAddress,
    string? UserAgent, string Environment, string? AppVersion, DateTime CreatedAt, ErrorStatus Status, int? ResolvedBy, string? ResolvedByName,
    DateTime? ResolvedAt, string? ResolutionNote, IReadOnlyList<ErrorLogSummaryDto> Related);

public sealed record ErrorStatusRequest(ErrorStatus Status, string? ResolutionNote);

public sealed class ErrorStatusRequestValidator : AbstractValidator<ErrorStatusRequest>
{
    public ErrorStatusRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.ResolutionNote).NotEmpty().When(x => x.Status is ErrorStatus.Resolved or ErrorStatus.Ignored)
            .WithMessage("Say what was done (or why it is ignored).");
        RuleFor(x => x.ResolutionNote).MaximumLength(1000);
    }
}

/// <summary>Search filters of the error log list (docs/specs/error-logging.md §7.3).</summary>
public sealed record ErrorLogQuery(DateOnly? From, DateOnly? To, IReadOnlyList<ErrorType>? Types, IReadOnlyList<ErrorSeverity>? Severities,
    IReadOnlyList<ErrorStatus>? Statuses, string? Module, int? UserId, string? Search);

/// <summary>
/// The error log screen: read every column, change only the resolution (AC24–AC27). The original details have no update
/// path here, and the database trigger refuses one from anywhere else.
/// </summary>
public sealed class ErrorLogService(IRbsDbContext db, ICurrentUser current, IClock clock)
{
    public const int MaxPageSize = 200;

    public async Task<PagedResult<ErrorLogSummaryDto>> SearchAsync(ErrorLogQuery f, PageQuery page, CancellationToken ct)
    {
        var q = db.ErrorLogs.AsNoTracking();
        if (f.From.HasValue) q = q.Where(e => e.CreatedAt >= clock.ToUtc(f.From.Value.ToDateTime(TimeOnly.MinValue)));
        if (f.To.HasValue) q = q.Where(e => e.CreatedAt < clock.ToUtc(f.To.Value.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        if (f.Types is { Count: > 0 } types) q = q.Where(e => types.Contains(e.ErrorType));
        if (f.Severities is { Count: > 0 } severities) q = q.Where(e => severities.Contains(e.Severity));
        if (f.Statuses is { Count: > 0 } statuses) q = q.Where(e => statuses.Contains(e.Status));
        if (!string.IsNullOrWhiteSpace(f.Module)) q = q.Where(e => e.Module == f.Module);
        if (f.UserId.HasValue) q = q.Where(e => e.UserId == f.UserId);
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim();
            var reference = s.ToUpperInvariant();
            q = Common.ErrorLogging.ErrorReference.IsValid(reference)
                ? q.Where(e => e.ReferenceId == reference)
                : q.Where(e => e.ErrorMessage.Contains(s) || (e.UserMessage != null && e.UserMessage.Contains(s)));
        }
        var size = Math.Min(page.SafeSize, MaxPageSize);
        var total = await q.CountAsync(ct);
        var rows = await Summaries(q.OrderByDescending(e => e.ErrorLogId).Skip((page.SafePage - 1) * size).Take(size)).ToListAsync(ct);
        return new PagedResult<ErrorLogSummaryDto>(rows, total, page.SafePage, size);
    }

    public async Task<ErrorLogDto> GetAsync(long id, CancellationToken ct)
    {
        var e = await db.ErrorLogs.AsNoTracking().FirstOrDefaultAsync(x => x.ErrorLogId == id, ct) ?? throw new NotFoundException("Error log", id);
        var names = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.UserId == e.UserId || u.UserId == e.ResolvedBy)
            .Select(u => new { u.UserId, Name = u.Staff != null ? u.Staff.FullName : u.Username }).ToDictionaryAsync(u => u.UserId, u => u.Name, ct);
        var related = e.CorrelationId is null ? [] : await Summaries(db.ErrorLogs.AsNoTracking()
            .Where(x => x.CorrelationId == e.CorrelationId && x.ErrorLogId != e.ErrorLogId).OrderBy(x => x.ErrorLogId).Take(50)).ToListAsync(ct);
        return new ErrorLogDto(e.ErrorLogId, e.ReferenceId, e.CorrelationId, e.ErrorType, e.Severity, e.ErrorCode, e.Source, e.Fingerprint, e.UserMessage,
            e.ErrorMessage, e.ExceptionType, e.InnerException, e.StackTrace, e.Module, e.ClassName, e.MethodName, e.PageUrl, e.HttpMethod, e.Endpoint,
            e.StatusCode, e.QueryParams, e.RequestBody, e.DurationMs, e.UserId, e.UserId is { } u ? names.GetValueOrDefault(u) : null, e.UserRole,
            e.OutletId, e.IpAddress, e.UserAgent, e.Environment, e.AppVersion, e.CreatedAt, e.Status, e.ResolvedBy,
            e.ResolvedBy is { } r ? names.GetValueOrDefault(r) : null, e.ResolvedAt, e.ResolutionNote, related);
    }

    public async Task<IReadOnlyList<string>> ModulesAsync(CancellationToken ct) =>
        await db.ErrorLogs.AsNoTracking().Where(e => e.Module != null).Select(e => e.Module!).Distinct().OrderBy(m => m).ToListAsync(ct);

    /// <summary>Sets the status and note; who and when are set here, and cleared when the error is reopened (AC26). Audited (AC27).</summary>
    public async Task<ErrorLogDto> SetStatusAsync(long id, ErrorStatusRequest r, CancellationToken ct)
    {
        var e = await db.ErrorLogs.FirstOrDefaultAsync(x => x.ErrorLogId == id, ct) ?? throw new NotFoundException("Error log", id);
        var before = new { e.Status, e.ResolutionNote, e.ResolvedBy, e.ResolvedAt };
        var closed = r.Status is ErrorStatus.Resolved or ErrorStatus.Ignored;
        var note = string.IsNullOrWhiteSpace(r.ResolutionNote) ? null : r.ResolutionNote.Trim();
        if (e.Status == r.Status && e.ResolutionNote == note) return await GetAsync(id, ct);
        e.Status = r.Status;
        e.ResolutionNote = note;
        if (closed)
        {
            e.ResolvedBy = current.UserId;
            e.ResolvedAt = clock.UtcNow;
        }
        else
        {
            e.ResolvedBy = null;
            e.ResolvedAt = null;
        }
        Audit.Write(db, current, clock, "ErrorStatus", nameof(ErrorLog), e.ReferenceId, before, new { e.Status, e.ResolutionNote, e.ResolvedBy, e.ResolvedAt });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private IQueryable<ErrorLogSummaryDto> Summaries(IQueryable<ErrorLog> q) => q.Select(e => new ErrorLogSummaryDto(e.ErrorLogId, e.ReferenceId,
        e.CreatedAt, e.ErrorType, e.Severity, e.Status, e.Source, e.Module, e.StatusCode, e.HttpMethod, e.Endpoint,
        e.ErrorMessage.Length > 200 ? e.ErrorMessage.Substring(0, 200) : e.ErrorMessage, e.UserId,
        db.Users.IgnoreQueryFilters().Where(u => u.UserId == e.UserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(),
        e.UserRole, e.OutletId));
}
