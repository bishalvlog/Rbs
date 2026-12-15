using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Rbs.Infrastructure.Persistence;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>Ready when the database answers: the tenant database in Single mode, the catalog in Multi mode.</summary>
public sealed class DatabaseHealthCheck(IServiceProvider services, TenantStore store, IConfiguration config) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (store.IsMulti)
        {
            await using var catalog = CatalogDbContext.Create(config);
            return await catalog.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Catalog database unreachable");
        }
        return await services.GetRequiredService<RbsDbContext>().Database.CanConnectAsync(ct)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Database unreachable");
    }
}
