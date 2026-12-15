using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rbs.Application.Abstractions;
using Rbs.Infrastructure.Persistence;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>Thrown when a tenant's database could not be migrated; the request is answered 503 and the next one retries.</summary>
public sealed class TenantUnavailableException(string tenantCode, Exception inner)
    : Exception($"The database of client '{tenantCode}' is not available.", inner);

/// <summary>
/// Migrates and seeds tenant databases. Single mode: the one database, at startup. Multi mode: startup only migrates the
/// catalog and adds new entries from Tenancy:Tenants; each tenant database is migrated the first time a request or
/// background job uses it (so clients added to the catalog later work without a restart), and all active tenants are
/// warmed up in the background without holding up startup.
/// </summary>
public sealed class TenantInitializer(
    IServiceScopeFactory scopes, TenantStore store, IOptions<TenancyOptions> options, IConfiguration config, IClock clock,
    ILogger<TenantInitializer> log)
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> _ready = new();
    private bool Enabled => config.GetValue("Database:MigrateOnStartup", true);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (!Enabled) return;
        if (!store.IsMulti)
        {
            await EnsureInitializedAsync(store.Default, ct);
            return;
        }
        await SyncCatalogAsync(ct);
        _ = Task.Run(() => WarmUpAsync(CancellationToken.None), CancellationToken.None);
    }

    /// <summary>Runs the tenant's migrations and seeding once per process; concurrent callers share the same run.</summary>
    public async Task EnsureInitializedAsync(Tenant tenant, CancellationToken ct = default)
    {
        if (!Enabled) return;
        var run = _ready.GetOrAdd(tenant.Code, _ => new Lazy<Task>(() => MigrateAsync(tenant)));
        try
        {
            await run.Value.WaitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ready.TryRemove(new KeyValuePair<string, Lazy<Task>>(tenant.Code, run)); // let the next caller retry
            throw new TenantUnavailableException(tenant.Code, ex);
        }
    }

    private async Task MigrateAsync(Tenant tenant)
    {
        await using var scope = scopes.CreateTenantScope(tenant);
        await scope.ServiceProvider.GetRequiredService<DbInitializer>().InitializeAsync();
        log.LogInformation("Database of tenant {Tenant} is up to date", tenant.Code);
    }

    private async Task WarmUpAsync(CancellationToken ct)
    {
        try
        {
            foreach (var tenant in await store.ListActiveAsync(ct))
            {
                try { await EnsureInitializedAsync(tenant, ct); }
                catch (TenantUnavailableException ex) { log.LogError(ex.InnerException, "Could not migrate the database of tenant {Tenant}", tenant.Code); }
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Tenant warm-up failed");
        }
    }

    /// <summary>Adds Tenancy:Tenants entries that are not in the catalog yet. Existing rows are never overwritten.</summary>
    private async Task SyncCatalogAsync(CancellationToken ct)
    {
        await using var catalog = CatalogDbContext.Create(config);
        await catalog.Database.MigrateAsync(ct);
        foreach (var seed in options.Value.Tenants)
        {
            var code = seed.Code.Trim().ToLowerInvariant();
            if (!TenantStore.IsValidCode(code)) throw new InvalidOperationException($"Tenancy:Tenants code '{seed.Code}' is invalid ({TenantStore.CodeRule}).");
            if (await catalog.Tenants.AnyAsync(t => t.Code == code, ct)) continue;
            catalog.Tenants.Add(new Tenant
            {
                Code = code, Name = seed.Name.Length > 0 ? seed.Name : code, Provider = seed.Provider, ConnectionString = seed.ConnectionString,
                Features = seed.Features, Settings = seed.Settings, IsActive = seed.IsActive, CreatedAt = clock.UtcNow,
            });
            log.LogInformation("Added tenant {Tenant} to the catalog", code);
        }
        await catalog.SaveChangesAsync(ct);
    }
}
