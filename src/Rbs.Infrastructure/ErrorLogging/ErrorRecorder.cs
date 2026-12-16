using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.ErrorLogging;

/// <summary>
/// Saves errors without slowing the request (AC15): <see cref="Record"/> only queues; this background writer masks each
/// entry and inserts it through its own scope, DbContext and connection, so a rolled-back request transaction cannot take
/// the row with it (AC17, E3). Whatever cannot reach the database goes to the fallback file (AC16, AC18). It never throws.
/// </summary>
public sealed class ErrorRecorder : BackgroundService, IErrorRecorder
{
    private readonly Channel<ErrorEntry> _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantStore _tenants;
    private readonly ErrorFileSink _file;
    private readonly ErrorLogOptions _options;
    private readonly IConfiguration _config;
    private readonly ILogger<ErrorRecorder> _log;
    private readonly ConcurrentDictionary<string, SecretMasker> _maskers = new();
    // correlation id -> reference of backend rows queued recently, so a web app report of the same call is merged (E7)
    private readonly ConcurrentDictionary<string, (string Reference, DateTime At)> _recent = new();
    private long _diverted;

    public ErrorRecorder(IServiceScopeFactory scopes, TenantStore tenants, ErrorFileSink file, IOptions<ErrorLogOptions> options,
        IConfiguration config, ILogger<ErrorRecorder> log)
    {
        _scopes = scopes;
        _tenants = tenants;
        _file = file;
        _options = options.Value;
        _config = config;
        _log = log;
        _queue = Channel.CreateBounded<ErrorEntry>(new BoundedChannelOptions(Math.Max(100, _options.QueueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait, // TryWrite then fails at once instead of blocking: the entry goes to the file
            SingleReader = true,
        });
    }

    /// <summary>Version of the running backend (AppVersion column): the informational version, with the git commit when known.</summary>
    public static string AppVersion { get; } = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        is { } v ? (v.Length > 50 ? v[..50] : v) : "unknown";

    public void Record(ErrorEntry entry)
    {
        try
        {
            if (entry.Source == ErrorSource.Backend && entry.CorrelationId is { } cid && entry.MergeIntoReferenceId is null)
                _recent[Key(entry.TenantCode, cid)] = (entry.ReferenceId, DateTime.UtcNow);
            if (_queue.Writer.TryWrite(entry)) return;
            Interlocked.Increment(ref _diverted);
            _file.Write(MaskerFor(null).Sanitize(entry), entry.TenantCode, "queue full");
        }
        catch (Exception)
        {
            // logging must never break the caller (E1)
        }
    }

    /// <summary>Reference of a backend row of this request, when it was queued in the last few minutes.</summary>
    public string? RecentReference(string? tenantCode, string correlationId) =>
        _recent.TryGetValue(Key(tenantCode, correlationId), out var hit) && hit.At > DateTime.UtcNow.AddMinutes(-5) ? hit.Reference : null;

    private static string Key(string? tenant, string correlationId) => $"{tenant}|{correlationId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<ErrorEntry>();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(stoppingToken))
            {
                batch.Clear();
                while (batch.Count < 200 && _queue.Reader.TryRead(out var entry)) batch.Add(entry);
                if (Interlocked.Exchange(ref _diverted, 0) is var diverted and > 0)
                    batch.Add(new ErrorEntry
                    {
                        ErrorType = ErrorType.Api, Severity = ErrorSeverity.Warning, ErrorCode = "QUEUE_FULL", Module = "ErrorLogs",
                        ClassName = nameof(ErrorRecorder), MethodName = nameof(Record), TenantCode = _tenants.IsMulti ? null : TenancyOptions.DefaultTenantCode,
                        ErrorMessage = $"{diverted} errors were written to the fallback file because the error queue was full.",
                        Environment = EnvironmentName, AppVersion = AppVersion,
                    });
                foreach (var group in batch.GroupBy(e => e.TenantCode))
                    await WriteAsync(group.Key, group.ToList(), stoppingToken);
                PruneRecent();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        // shutting down: whatever is still queued goes to the file rather than being lost
        while (_queue.Reader.TryRead(out var left)) _file.Write(MaskerFor(null).Sanitize(left), left.TenantCode, "shutdown");
    }

    private string EnvironmentName => _config["ASPNETCORE_ENVIRONMENT"] ?? _config["DOTNET_ENVIRONMENT"] ?? "Production";

    private async Task WriteAsync(string? tenantCode, List<ErrorEntry> entries, CancellationToken ct)
    {
        Tenant? tenant = null;
        try
        {
            tenant = !_tenants.IsMulti ? _tenants.Default : tenantCode is null ? null : await _tenants.FindAsync(tenantCode, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Error log could not look up client {Tenant}", tenantCode);
        }
        var masker = MaskerFor(tenant);
        var clean = entries.Select(masker.Sanitize).ToList();
        if (tenant is null)
        {
            // no client database to write to (E4, E5)
            foreach (var e in clean) _file.Write(e, tenantCode, "no client");
            return;
        }
        try
        {
            await using var scope = _scopes.CreateTenantScope(tenant);
            var db = scope.ServiceProvider.GetRequiredService<RbsDbContext>();
            var userIds = clean.Where(e => e.UserId is not null).Select(e => e.UserId!.Value).Distinct().ToList();
            var users = userIds.Count == 0 ? [] : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.UserId))
                .Select(u => new { u.UserId, Role = u.Role!.Name }).ToDictionaryAsync(u => u.UserId, u => u.Role, ct);

            foreach (var e in clean.Where(e => e.MergeIntoReferenceId is not null))
            {
                // the web app reported a call the API already saved: fill its empty page address, nothing else (E7)
                var merged = await db.ErrorLogs.Where(x => x.ReferenceId == e.MergeIntoReferenceId && x.PageUrl == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.PageUrl, e.PageUrl), ct);
                if (merged == 0 && !await db.ErrorLogs.AnyAsync(x => x.ReferenceId == e.MergeIntoReferenceId, ct))
                    db.ErrorLogs.Add(ToRow(e with { MergeIntoReferenceId = null }, null)); // backend row was lost (file): keep the report
            }
            foreach (var e in clean.Where(e => e.MergeIntoReferenceId is null))
                db.ErrorLogs.Add(ToRow(e, e.UserId is { } uid ? users.GetValueOrDefault(uid) : null));
            // users may have been deleted for real (never in this app, but the FK must not lose the error)
            foreach (var row in db.ChangeTracker.Entries<ErrorLog>().Select(x => x.Entity))
            {
                if (row.UserId is { } u && !users.ContainsKey(u)) row.UserId = null;
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // the database is down or the table is missing: keep the rows in the file (AC16). Logged to the console only:
            // this class's category is skipped by the error-log sink, so it cannot loop (E1).
            _log.LogWarning(ex, "Could not save {Count} error rows for client {Tenant}; written to the fallback file", clean.Count, tenant.Code);
            foreach (var e in clean) _file.Write(e, tenant.Code, "database: " + ex.GetType().Name);
        }
    }

    private static ErrorLog ToRow(ErrorEntry e, string? role) => new()
    {
        ReferenceId = e.ReferenceId, CorrelationId = e.CorrelationId, ErrorType = e.ErrorType, Severity = e.Severity, ErrorCode = e.ErrorCode,
        Source = e.Source, Fingerprint = e.Fingerprint(), UserMessage = e.UserMessage, ErrorMessage = e.ErrorMessage, ExceptionType = e.ExceptionType,
        InnerException = e.InnerException, StackTrace = e.StackTrace, Module = e.Module, ClassName = e.ClassName, MethodName = e.MethodName,
        PageUrl = e.PageUrl, HttpMethod = e.HttpMethod, Endpoint = e.Endpoint, StatusCode = e.StatusCode, QueryParams = e.QueryParams,
        RequestBody = e.RequestBody, DurationMs = e.DurationMs, UserId = e.UserId, UserRole = e.UserRole ?? (role is null ? null : SecretMasker.Cut(role, 100)),
        OutletId = e.OutletId, IpAddress = e.IpAddress, UserAgent = e.UserAgent, Environment = e.Environment, AppVersion = e.AppVersion,
        CreatedAt = e.CreatedAt, Status = ErrorStatus.New,
    };

    private void PruneRecent()
    {
        if (_recent.Count < 1000) return;
        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        foreach (var (key, value) in _recent)
            if (value.At < cutoff) _recent.TryRemove(key, out _);
    }

    /// <summary>The masker for one client: configured secrets plus that client's own connection string.</summary>
    public SecretMasker MaskerFor(Tenant? tenant) => _maskers.GetOrAdd(tenant?.Code ?? "", _ =>
    {
        var secrets = ConfiguredSecrets(_config).ToList();
        if (tenant is not null) secrets.AddRange(ConnectionStringSecrets(tenant.ConnectionString));
        return new SecretMasker(secrets, _options.MaskPersonalData);
    });

    /// <summary>Values of settings that are secrets: connection strings (and their passwords), keys, tokens and passwords.</summary>
    public static IEnumerable<string> ConfiguredSecrets(IConfiguration config)
    {
        foreach (var (key, value) in config.AsEnumerable())
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            var name = key[(key.LastIndexOf(':') + 1)..];
            if (key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase))
                foreach (var s in ConnectionStringSecrets(value)) yield return s;
            // numbers and switches under names like AccessTokenMinutes or SecureCookies are settings, not secrets
            else if (value.Length >= 8 && !bool.TryParse(value, out _) && !double.TryParse(value, out _)
                     && (SecretMasker.IsSensitiveName(name) || name.EndsWith("key", StringComparison.OrdinalIgnoreCase)))
                yield return value;
        }
    }

    public static IEnumerable<string> ConnectionStringSecrets(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) yield break;
        yield return connectionString;
        foreach (var part in connectionString.Split(';'))
        {
            var at = part.IndexOf('=');
            if (at > 0 && part[..at].Trim().ToLowerInvariant() is "password" or "pwd") yield return part[(at + 1)..].Trim();
        }
    }
}

/// <summary>The local fallback: one masked JSON object per line in logs/errors-yyyyMMdd.json (AC16). Never throws.</summary>
public sealed class ErrorFileSink(IOptions<ErrorLogOptions> options, IHostEnvironment env)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly Lock _gate = new();

    public string Folder => Path.IsPathRooted(options.Value.FallbackPath) ? options.Value.FallbackPath : Path.Combine(env.ContentRootPath, options.Value.FallbackPath);

    public const string FilePrefix = "errors-";

    /// <summary>Writes an entry that has already been masked.</summary>
    public void Write(ErrorEntry masked, string? tenantCode, string reason)
    {
        try
        {
            var line = JsonSerializer.Serialize(new { tenant = tenantCode, reason, entry = masked with { TenantCode = null } }, Json);
            lock (_gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"{FilePrefix}{masked.CreatedAt:yyyyMMdd}.json"), line + "\n");
            }
        }
        catch (Exception)
        {
            // nowhere left to write: the console still has the Serilog line
        }
    }

    /// <summary>Deletes fallback files whose day is before <paramref name="cutoffUtc"/> (AC30). Returns how many were deleted.</summary>
    public int DeleteBefore(DateTime cutoffUtc)
    {
        if (!Directory.Exists(Folder)) return 0;
        var deleted = 0;
        foreach (var path in Directory.EnumerateFiles(Folder, FilePrefix + "*.json"))
        {
            var day = Path.GetFileNameWithoutExtension(path)[FilePrefix.Length..];
            if (!DateTime.TryParseExact(day, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var date) || date.AddDays(1) > cutoffUtc) continue;
            lock (_gate)
            {
                File.Delete(path);
                deleted++;
            }
        }
        return deleted;
    }
}
