using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

/// <summary>
/// One error or exception, with every detail in its own column (docs/specs/error-logging.md). The original details never
/// change: a database trigger allows updates only to the resolution columns (and filling an empty PageUrl), and deletes
/// only of rows older than 3 months (the Hangfire clean-up job).
/// </summary>
public class ErrorLog
{
    public long ErrorLogId { get; set; }
    /// <summary>Short code shown to the user, e.g. ERR-7K3QX9.</summary>
    public string ReferenceId { get; set; } = "";
    public string? CorrelationId { get; set; }

    public ErrorType ErrorType { get; set; }
    public ErrorSeverity Severity { get; set; }
    public string? ErrorCode { get; set; }
    public ErrorSource Source { get; set; }
    /// <summary>Hash of exception type, endpoint and failing method: rows with the same fingerprint are the same fault.</summary>
    public string? Fingerprint { get; set; }

    public string? UserMessage { get; set; }
    public string ErrorMessage { get; set; } = "";
    public string? ExceptionType { get; set; }
    public string? InnerException { get; set; }
    public string? StackTrace { get; set; }

    public string? Module { get; set; }
    public string? ClassName { get; set; }
    public string? MethodName { get; set; }
    public string? PageUrl { get; set; }

    public string? HttpMethod { get; set; }
    public string? Endpoint { get; set; }
    public int? StatusCode { get; set; }
    public string? QueryParams { get; set; }
    public string? RequestBody { get; set; }
    public int? DurationMs { get; set; }

    public int? UserId { get; set; }
    public string? UserRole { get; set; }
    public int? OutletId { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }

    public string Environment { get; set; } = "";
    public string? AppVersion { get; set; }
    public DateTime CreatedAt { get; set; }

    // the only columns that change after the row is written
    public ErrorStatus Status { get; set; } = ErrorStatus.New;
    public int? ResolvedBy { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
}
