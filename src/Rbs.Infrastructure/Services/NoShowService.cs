using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rbs.Application.Abstractions;
using Rbs.Application.Features.Tables;
using Rbs.Infrastructure.Persistence;

namespace Rbs.Infrastructure.Services;

/// <summary>Marks reservations as no-shows once they are later than the outlet's no-show time (FR-TBL-05). Runs every minute.</summary>
public sealed class NoShowService(IServiceScopeFactory scopes, ILogger<NoShowService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<RbsDbContext>();
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var marked = await ReservationService.MarkNoShowsAsync(db, clock.UtcNow, stoppingToken);
                if (marked > 0) log.LogInformation("Marked {Count} reservations as no-show", marked);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "No-show check failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
