using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rbs.Application.Abstractions;
using Rbs.Application.Features.Tables;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.Services;

/// <summary>Marks reservations as no-shows once they are later than the outlet's no-show time (FR-TBL-05). Runs every minute for every tenant.</summary>
public sealed class NoShowService(IServiceScopeFactory scopes, TenantStore tenants, TenantInitializer initializer, ILogger<NoShowService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            IReadOnlyList<Tenant> active;
            try
            {
                active = await tenants.ListActiveAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "No-show check could not list tenants");
                continue;
            }
            foreach (var tenant in active)
            {
                try
                {
                    await initializer.EnsureInitializedAsync(tenant, stoppingToken);
                    await using var scope = scopes.CreateTenantScope(tenant);
                    var db = scope.ServiceProvider.GetRequiredService<RbsDbContext>();
                    var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                    var marked = await ReservationService.MarkNoShowsAsync(db, clock.UtcNow, stoppingToken);
                    if (marked > 0) log.LogInformation("Marked {Count} reservations of tenant {Tenant} as no-show", marked, tenant.Code);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError(ex, "No-show check failed for tenant {Tenant}", tenant.Code);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
