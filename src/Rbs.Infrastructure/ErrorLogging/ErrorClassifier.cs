using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Rbs.Application.Common;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Domain.Common;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.ErrorLogging;

/// <summary>ErrorType, Severity and ErrorCode of a failure (docs/specs/error-logging.md AC1–AC6).</summary>
public sealed record ErrorKind(ErrorType Type, ErrorSeverity Severity, string? Code);

public static class ErrorClassifier
{
    // PostgreSQL SQLSTATEs that mean the database itself is unreachable or refusing work
    private static readonly HashSet<string> PgCritical = ["28P01", "28000", "3D000", "53300", "57P01", "57P02", "57P03"];
    // SQL Server error numbers for network, login and unavailable-database failures
    private static readonly HashSet<int> SqlCritical = [-1, 2, 53, 233, 4060, 18456, 10053, 10054, 10060, 40613, 40197, 40501];

    /// <summary>Classifies an exception; <paramref name="status"/> is the HTTP status it was answered with, when there was a request.</summary>
    public static ErrorKind Classify(Exception ex, int? status = null)
    {
        var chain = ErrorCapture.Chain(ex).ToList();

        if (chain.OfType<PostgresException>().FirstOrDefault() is { } pg)
            return new(ErrorType.Database, pg.SqlState.StartsWith("08") || PgCritical.Contains(pg.SqlState) ? ErrorSeverity.Critical : ErrorSeverity.Error, pg.SqlState);
        if (chain.OfType<SqlException>().FirstOrDefault() is { } sql)
            return new(ErrorType.Database, SqlCritical.Contains(sql.Number) ? ErrorSeverity.Critical : ErrorSeverity.Error, sql.Number.ToString());
        if (chain.OfType<NpgsqlException>().FirstOrDefault() is { } npg)
            return chain.Any(e => e is TimeoutException)
                ? new(ErrorType.Database, ErrorSeverity.Error, "TIMEOUT")
                : new(ErrorType.Database, ErrorSeverity.Critical, "CONNECTION");
        if (ex is TenantUnavailableException) return new(ErrorType.Database, ErrorSeverity.Critical, "TENANT_UNAVAILABLE");

        switch (ex)
        {
            case FluentValidation.ValidationException: return new(ErrorType.User, ErrorSeverity.Info, "VALIDATION");
            case NotFoundException: return new(ErrorType.User, ErrorSeverity.Info, "NOT_FOUND");
            case ConflictException or DbUpdateConcurrencyException: return new(ErrorType.User, ErrorSeverity.Info, "CONFLICT");
            case ForbiddenException: return new(ErrorType.User, ErrorSeverity.Warning, "FORBIDDEN");
            case AuthenticationFailedException: return new(ErrorType.User, ErrorSeverity.Warning, "SIGN_IN_FAILED");
            case LockedException: return new(ErrorType.User, ErrorSeverity.Warning, "LOCKED");
            case DomainException d: return new(ErrorType.User, ErrorSeverity.Info, d.Code ?? "BUSINESS_RULE");
            case TenantNotResolvedException: return new(ErrorType.User, ErrorSeverity.Info, "CLIENT_REQUIRED");
        }

        if (ex is DbUpdateException || chain.Any(e => e.GetType().FullName == "Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException"))
            return new(ErrorType.Database, ErrorSeverity.Error, "DB_UPDATE");
        if (chain.Any(IsExternal)) return new(ErrorType.External, ErrorSeverity.Error, "EXTERNAL");
        // anything else answered with a 4xx (bad request bodies, too large) is the caller's mistake, not a fault
        return status is >= 400 and < 500 ? FromStatus(status.Value) : new(ErrorType.Api, ErrorSeverity.Error, null);
    }

    private static bool IsExternal(Exception e) =>
        e is HttpRequestException or SocketException
        || (e is TaskCanceledException && e.InnerException is TimeoutException)
        || e.GetType().Namespace?.StartsWith("MailKit", StringComparison.Ordinal) == true
        || e.GetType().Namespace?.StartsWith("MimeKit", StringComparison.Ordinal) == true;

    /// <summary>An error response that was written without an exception (model binding, client checks, rate limits, health).</summary>
    public static ErrorKind FromStatus(int status) => status switch
    {
        400 => new(ErrorType.User, ErrorSeverity.Info, "VALIDATION"),
        401 => new(ErrorType.User, ErrorSeverity.Warning, "UNAUTHORIZED"),
        403 => new(ErrorType.User, ErrorSeverity.Warning, "FORBIDDEN"),
        404 => new(ErrorType.User, ErrorSeverity.Info, "NOT_FOUND"),
        405 => new(ErrorType.User, ErrorSeverity.Info, "METHOD_NOT_ALLOWED"),
        409 => new(ErrorType.User, ErrorSeverity.Info, "CONFLICT"),
        413 => new(ErrorType.User, ErrorSeverity.Info, "TOO_LARGE"),
        415 => new(ErrorType.User, ErrorSeverity.Info, "UNSUPPORTED_MEDIA_TYPE"),
        422 => new(ErrorType.User, ErrorSeverity.Info, "BUSINESS_RULE"),
        423 => new(ErrorType.User, ErrorSeverity.Warning, "LOCKED"),
        429 => new(ErrorType.User, ErrorSeverity.Warning, "RATE_LIMITED"),
        503 => new(ErrorType.Api, ErrorSeverity.Critical, "UNAVAILABLE"),
        >= 500 => new(ErrorType.Api, ErrorSeverity.Error, $"HTTP_{status}"),
        _ => new(ErrorType.User, ErrorSeverity.Info, $"HTTP_{status}"),
    };

    /// <summary>Class and method of the innermost frame of the app's own code (Rbs.*), async state machines unwrapped.</summary>
    public static (string? ClassName, string? MethodName) AppFrame(Exception ex)
    {
        foreach (var e in ErrorCapture.Chain(ex).Reverse())
        {
            StackFrame[] frames;
            try { frames = new StackTrace(e, false).GetFrames(); }
            catch (Exception) { continue; }
            foreach (var frame in frames)
            {
                if (frame.GetMethod() is not MethodBase m || m.DeclaringType is not { } type) continue;
                var (cls, method) = Unwrap(type, m.Name);
                if (cls.Namespace?.StartsWith("Rbs.", StringComparison.Ordinal) != true) continue;
                return (cls.Name, method);
            }
        }
        return (null, null);
    }

    public static (Type Class, string Method) Unwrap(Type type, string method)
    {
        // "<SalesAsync>d__12.MoveNext" and lambdas "<>c__DisplayClass5_0.<SalesAsync>b__0" live inside the real class
        while (type.IsNested && type.Name.StartsWith('<'))
        {
            var close = type.Name.IndexOf('>');
            if (close > 1) method = type.Name[1..close];
            type = type.DeclaringType!;
        }
        if (method.StartsWith('<') && method.IndexOf('>') is var c and > 1) method = method[1..c];
        if (type.IsNested && type.Name.StartsWith("<>")) type = type.DeclaringType!;
        return (type, method);
    }

    /// <summary>Inner exception types and messages, outermost first, one per line.</summary>
    public static string? InnerChain(Exception ex)
    {
        var inner = ErrorCapture.Chain(ex).Skip(1).Select(e => $"{e.GetType().FullName}: {e.Message}").ToList();
        return inner.Count == 0 ? null : string.Join('\n', inner);
    }

    /// <summary>Business area of a background class or service: the Module column outside requests.</summary>
    public static string? ModuleOf(string? className) => className switch
    {
        null => null,
        "KotPrintQueue" or "TenantKotPrintQueue" => "Printing",
        "HttpSmsSender" => "Sms",
        "SmtpEmailSender" => "Email",
        "NoShowService" => "Reservations",
        "ErrorLogCleanupJob" => "ErrorLogs",
        "TenantInitializer" or "DbInitializer" => "Database",
        _ => null,
    };

    /// <summary>Errors of the printing, SMS and email code are failures of an outside device or service.</summary>
    public static bool IsExternalModule(string? module) => module is "Printing" or "Sms" or "Email";
}
