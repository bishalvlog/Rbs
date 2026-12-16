using Hangfire;
using Hangfire.Common;
using Hangfire.PostgreSql;
using Hangfire.SqlServer;
using Hangfire.States;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Rbs.Application.Abstractions;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Persistence.Providers;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.ErrorLogging;

/// <summary>
/// Hangfire job "error-logs-cleanup", daily at 03:00 Asia/Kathmandu: deletes every error row older than the retention
/// period (3 months, never less) in every client database, 5,000 rows at a time, and the old fallback files (AC28–AC31).
/// </summary>
public sealed class ErrorLogCleanupJob(IServiceScopeFactory scopes, TenantStore tenants, TenantInitializer initializer, IClock clock,
    IErrorRecorder recorder, ErrorFileSink fallback, IOptions<ErrorLogOptions> options, IConfiguration config, ILogger<ErrorLogCleanupJob> log)
{
    public const string JobId = "error-logs-cleanup";
    public const int BatchSize = 5000;

    /// <summary>Rows created before this moment are deleted.</summary>
    public static DateTime CutoffFor(DateTime utcNow, int retentionMonths) =>
        utcNow.AddMonths(-Math.Max(ErrorLogOptions.MinimumRetentionMonths, retentionMonths));

    // a run still going at the next schedule makes the next one wait and give up, rather than run twice (E20)
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    [AutomaticRetry(Attempts = 3, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    public async Task RunAsync(CancellationToken ct)
    {
        var months = options.Value.EffectiveRetentionMonths;
        var cutoff = CutoffFor(clock.UtcNow, months);
        var failures = new List<Exception>();
        foreach (var tenant in await tenants.ListActiveAsync(ct))
        {
            try
            {
                await initializer.EnsureInitializedAsync(tenant, ct);
                await using var scope = scopes.CreateTenantScope(tenant);
                var db = scope.ServiceProvider.GetRequiredService<RbsDbContext>();
                var deleted = await DeleteOlderThanAsync(db, cutoff, ct);
                log.LogInformation("Error log clean-up deleted {Count} rows of client {Tenant}", deleted, tenant.Code);
                recorder.Record(Summary(tenant.Code, $"Error log clean-up deleted {deleted} rows created before {cutoff:yyyy-MM-dd HH:mm} UTC (kept {months} months).",
                    ErrorSeverity.Info, null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // one client's failure does not stop the others; Hangfire retries the whole run afterwards (AC29)
                var entry = Summary(tenant.Code, $"Error log clean-up failed for client {tenant.Code}: {ex.Message}", ErrorSeverity.Error, ex);
                ErrorCapture.Mark(ex, entry.ReferenceId);
                recorder.Record(entry);
                failures.Add(ex);
            }
        }
        var files = fallback.DeleteBefore(cutoff);
        if (files > 0) log.LogInformation("Error log clean-up deleted {Count} fallback files", files);
        if (failures.Count > 0) throw new AggregateException("Error log clean-up failed for some clients.", failures);
    }

    /// <summary>Deletes in batches so no statement holds the table for long (AC29). The trigger refuses rows younger than 3 months.</summary>
    public static async Task<int> DeleteOlderThanAsync(RbsDbContext db, DateTime cutoff, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var ids = await db.ErrorLogs.Where(e => e.CreatedAt < cutoff).OrderBy(e => e.ErrorLogId).Select(e => e.ErrorLogId).Take(BatchSize).ToListAsync(ct);
            if (ids.Count == 0) return total;
            total += await db.ErrorLogs.Where(e => ids.Contains(e.ErrorLogId)).ExecuteDeleteAsync(ct);
            if (ids.Count < BatchSize) return total;
        }
    }

    private ErrorEntry Summary(string tenant, string message, ErrorSeverity severity, Exception? ex) => new()
    {
        TenantCode = tenant, ErrorType = ErrorType.Job, Severity = severity, ErrorCode = severity == ErrorSeverity.Info ? "CLEANUP" : "CLEANUP_FAILED",
        Module = "ErrorLogs", ClassName = nameof(ErrorLogCleanupJob), MethodName = nameof(RunAsync), ErrorMessage = message,
        ExceptionType = ex?.GetType().FullName, InnerException = ex is null ? null : ErrorClassifier.InnerChain(ex), StackTrace = ex?.ToString(),
        Environment = config["ASPNETCORE_ENVIRONMENT"] ?? "Production", AppVersion = ErrorRecorder.AppVersion, CreatedAt = clock.UtcNow,
    };
}

/// <summary>Saves a Hangfire job that failed (after its own handling) as a Job error, unless that failure was saved already.</summary>
public sealed class HangfireFailureFilter(IErrorRecorder recorder, TenantStore tenants, IConfiguration config) : JobFilterAttribute, IElectStateFilter
{
    public void OnStateElection(ElectStateContext context)
    {
        if (context.CandidateState is not FailedState failed || ErrorCapture.Find(failed.Exception) is not null) return;
        var ex = failed.Exception;
        var (cls, method) = ErrorClassifier.AppFrame(ex);
        var entry = new ErrorEntry
        {
            TenantCode = tenants.IsMulti ? null : TenancyOptions.DefaultTenantCode, ErrorType = ErrorType.Job, Severity = ErrorSeverity.Error,
            ErrorCode = "JOB_FAILED", Module = ErrorClassifier.ModuleOf(cls) ?? "Jobs",
            ClassName = cls ?? context.BackgroundJob.Job?.Type.Name, MethodName = method ?? context.BackgroundJob.Job?.Method.Name,
            ErrorMessage = $"Background job {context.BackgroundJob.Id} failed: {ex.Message}", ExceptionType = ex.GetType().FullName,
            InnerException = ErrorClassifier.InnerChain(ex), StackTrace = ex.StackTrace,
            Environment = config["ASPNETCORE_ENVIRONMENT"] ?? "Production", AppVersion = ErrorRecorder.AppVersion,
        };
        ErrorCapture.Mark(ex, entry.ReferenceId);
        recorder.Record(entry);
    }
}

/// <summary>
/// Hangfire's storage, kept with the app's data (AC33, open question 11): in Single mode the client database, in Multi mode the
/// catalog, always in its own "hangfire" schema and on the engine of Database:Provider. Hangfire creates its own tables.
/// </summary>
public static class HangfireSetup
{
    public const string Schema = "hangfire";

    public static bool Enabled(IConfiguration config) => config.GetValue("Hangfire:Enabled", true);

    public static (DatabaseProvider Provider, string ConnectionString) Storage(IConfiguration config)
    {
        var multi = config.GetValue<TenancyMode>($"{TenancyOptions.Section}:Mode") == TenancyMode.Multi;
        var cs = config.GetConnectionString(multi ? "Catalog" : "Rbs") ?? "";
        return (DatabaseProviders.FromConfig(config), cs);
    }

    public static IServiceCollection AddErrorLogJobs(this IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<ErrorLogCleanupJob>();
        if (!Enabled(config)) return services;
        var (provider, cs) = Storage(config);
        services.AddHangfire((sp, c) =>
        {
            c.SetDataCompatibilityLevel(CompatibilityLevel.Version_180).UseSimpleAssemblyNameTypeSerializer().UseRecommendedSerializerSettings()
                .UseFilter(new HangfireFailureFilter(sp.GetRequiredService<IErrorRecorder>(), sp.GetRequiredService<TenantStore>(), config));
            // the schema is installed by HangfireBootstrapper (with retries), so building the storage never needs the database (E22)
            if (provider == DatabaseProvider.SqlServer)
                c.UseSqlServerStorage(cs, new SqlServerStorageOptions { SchemaName = Schema, PrepareSchemaIfNecessary = false });
            else
                c.UsePostgreSqlStorage(o => o.UseNpgsqlConnection(cs), new PostgreSqlStorageOptions { SchemaName = Schema, PrepareSchemaIfNecessary = false });
        });
        services.AddHostedService<HangfireBootstrapper>();
        return services;
    }
}

/// <summary>
/// Creates Hangfire's tables and the recurring job, then starts the job server. While the storage is unreachable the API
/// still serves requests: it retries every minute and records one Critical error (E22).
/// </summary>
public sealed class HangfireBootstrapper(IServiceProvider services, IConfiguration config, IErrorRecorder recorder, TenantStore tenants,
    ILogger<HangfireBootstrapper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reported = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await InstallSchemaAsync(stoppingToken);
                var zone = TimeZoneInfo.FindSystemTimeZoneById(config["Rbs:TimeZone"] ?? "Asia/Kathmandu");
                services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ErrorLogCleanupJob>(ErrorLogCleanupJob.JobId,
                    j => j.RunAsync(CancellationToken.None), config["ErrorLogs:CleanupCron"] ?? "0 3 * * *", new RecurringJobOptions { TimeZone = zone });
                break;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "Hangfire storage is not reachable; retrying in a minute");
                if (!reported)
                {
                    reported = true;
                    var entry = new ErrorEntry
                    {
                        TenantCode = tenants.IsMulti ? null : TenancyOptions.DefaultTenantCode, ErrorType = ErrorType.Job, Severity = ErrorSeverity.Critical,
                        ErrorCode = "HANGFIRE_STORAGE", Module = "ErrorLogs", ClassName = nameof(HangfireBootstrapper), MethodName = nameof(ExecuteAsync),
                        ErrorMessage = "Hangfire storage is not reachable, so the error log clean-up cannot run: " + ex.Message,
                        ExceptionType = ex.GetType().FullName, InnerException = ErrorClassifier.InnerChain(ex), StackTrace = ex.StackTrace,
                        Environment = config["ASPNETCORE_ENVIRONMENT"] ?? "Production", AppVersion = ErrorRecorder.AppVersion,
                    };
                    ErrorCapture.Mark(ex, entry.ReferenceId);
                    recorder.Record(entry);
                }
                try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
        if (stoppingToken.IsCancellationRequested) return;

        // one worker is enough for one daily job; several API servers share the storage and the job still runs once (E19)
        using var server = new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 1, ServerName = $"rbs-{Environment.MachineName}" },
            services.GetRequiredService<JobStorage>());
        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) { }
        server.SendStop();
    }

    private async Task InstallSchemaAsync(CancellationToken ct)
    {
        var (provider, cs) = HangfireSetup.Storage(config);
        if (provider == DatabaseProvider.SqlServer)
        {
            await using var connection = new SqlConnection(cs);
            await connection.OpenAsync(ct);
            SqlServerObjectsInstaller.Install(connection, HangfireSetup.Schema, enableHeavyMigrations: true);
        }
        else
        {
            await using var connection = new NpgsqlConnection(cs);
            await connection.OpenAsync(ct);
            PostgreSqlObjectsInstaller.Install(connection, HangfireSetup.Schema);
        }
    }
}
