using System.Security.Cryptography;
using System.Text;
using Rbs.Domain.Enums;

namespace Rbs.Application.Common.ErrorLogging;

/// <summary>
/// An error on its way to the ErrorLogs table: built where the error is caught (exception handler, Serilog sink, web app
/// report), queued, then masked and saved in the background. Unmasked until <see cref="SecretMasker"/> runs on the writer.
/// </summary>
public sealed record ErrorEntry
{
    public string ReferenceId { get; init; } = ErrorReference.New();
    /// <summary>The client (tenant) database to save it in; null = unknown, saved to the local file only.</summary>
    public string? TenantCode { get; init; }
    public string? CorrelationId { get; init; }
    public ErrorType ErrorType { get; init; }
    public ErrorSeverity Severity { get; init; }
    public string? ErrorCode { get; init; }
    public ErrorSource Source { get; init; } = ErrorSource.Backend;
    public string? UserMessage { get; init; }
    public string ErrorMessage { get; init; } = "";
    public string? ExceptionType { get; init; }
    public string? InnerException { get; init; }
    public string? StackTrace { get; init; }
    public string? Module { get; init; }
    public string? ClassName { get; init; }
    public string? MethodName { get; init; }
    public string? PageUrl { get; init; }
    public string? HttpMethod { get; init; }
    public string? Endpoint { get; init; }
    public int? StatusCode { get; init; }
    public string? QueryParams { get; init; }
    public string? RequestBody { get; init; }
    public int? DurationMs { get; init; }
    public int? UserId { get; init; }
    public string? UserRole { get; init; }
    public int? OutletId { get; init; }
    public string? IpAddress { get; init; }
    public string? UserAgent { get; init; }
    public string Environment { get; init; } = "";
    public string? AppVersion { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    /// <summary>Web app reports of a failed call the API already logged: fill that row's empty PageUrl instead of adding a row.</summary>
    public string? MergeIntoReferenceId { get; init; }

    public string Fingerprint()
    {
        var key = $"{ErrorType}|{ExceptionType}|{Endpoint}|{ClassName}.{MethodName}|{ErrorCode}";
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }
}

/// <summary>Accepts errors without blocking or throwing: they are saved in the background (ErrorLogs, or the local file).</summary>
public interface IErrorRecorder
{
    void Record(ErrorEntry entry);
}

/// <summary>Short reference codes users can read out: ERR- and 6 characters without look-alikes (0/O, 1/I/L).</summary>
public static class ErrorReference
{
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    public const string Prefix = "ERR-";

    public static string New() => Prefix + RandomNumberGenerator.GetString(Alphabet, 6);

    public static bool IsValid(string? value) =>
        value is { Length: 10 } && value.StartsWith(Prefix, StringComparison.Ordinal) && value[4..].All(c => Alphabet.Contains(c));
}

/// <summary>Settings of the "ErrorLogs" section.</summary>
public sealed class ErrorLogOptions
{
    public const string Section = "ErrorLogs";
    /// <summary>Months a row is kept before the clean-up job deletes it. Never below <see cref="MinimumRetentionMonths"/> (the trigger protects younger rows).</summary>
    public int RetentionMonths { get; set; } = MinimumRetentionMonths;
    public const int MinimumRetentionMonths = 3;
    /// <summary>Folder of the fallback files (errors-yyyyMMdd.json), relative to the app folder unless absolute.</summary>
    public string FallbackPath { get; set; } = "logs";
    /// <summary>False: Info rows (validation errors, not found, conflicts) are not saved.</summary>
    public bool SaveInfo { get; set; } = true;
    /// <summary>True: customer names, phones, emails, PAN and addresses in request bodies are masked too.</summary>
    public bool MaskPersonalData { get; set; }
    /// <summary>Errors waiting to be saved; past this they go straight to the fallback file.</summary>
    public int QueueCapacity { get; set; } = 5000;
    /// <summary>Largest web app report accepted by POST /client-errors.</summary>
    public int ClientMaxBytes { get; set; } = 16 * 1024;

    public int EffectiveRetentionMonths => Math.Max(MinimumRetentionMonths, RetentionMonths);
}

/// <summary>Marks exceptions that already have an error row, so one failure seen by several layers is saved once (E6).</summary>
public static class ErrorCapture
{
    private const string Key = "Rbs.ErrorReference";

    public static void Mark(Exception ex, string referenceId)
    {
        try { ex.Data[Key] = referenceId; } catch (Exception) { /* read-only Data on some exception types */ }
    }

    /// <summary>The reference of this exception or any exception inside it, when one was saved already.</summary>
    public static string? Find(Exception? ex) => Chain(ex).Select(e => e.Data[Key] as string).FirstOrDefault(r => r is not null);

    /// <summary>The exception and everything inside it (inner exceptions, aggregate members), outermost first.</summary>
    public static IEnumerable<Exception> Chain(Exception? ex)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<Exception>();
        if (ex is not null) pending.Enqueue(ex);
        while (pending.TryDequeue(out var e) && seen.Count < 50)
        {
            if (!seen.Add(e)) continue;
            yield return e;
            if (e is AggregateException agg) foreach (var inner in agg.InnerExceptions) pending.Enqueue(inner);
            else if (e.InnerException is not null) pending.Enqueue(e.InnerException);
        }
    }

    /// <summary>True when one exception is the other or contains it.</summary>
    public static bool Related(Exception a, Exception b) =>
        Chain(a).Any(e => ReferenceEquals(e, b)) || Chain(b).Any(e => ReferenceEquals(e, a));
}
