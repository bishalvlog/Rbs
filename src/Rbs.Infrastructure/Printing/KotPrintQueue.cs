using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Kitchen;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Rendering;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.Printing;

/// <summary>The request-scoped face of the queue: tags each job with the current tenant, if the tenant prints KOTs.</summary>
public sealed class TenantKotPrintQueue(KotPrintQueue queue, ITenantContext tenant) : IKotPrintQueue
{
    public void Enqueue(int kotId)
    {
        if (tenant.HasFeature(TenantFeatures.KotPrinting)) queue.Enqueue(tenant.TenantCode, kotId);
    }
}

/// <summary>
/// Sends KOTs to the station's network ESC/POS printer (port 9100). Jobs are retried with back-off, so a printer or
/// network blip does not lose a ticket (NFR-AVL-03). Stations without a printer rely on the kitchen display.
/// </summary>
public sealed class KotPrintQueue(IServiceScopeFactory scopes, TenantStore tenants, TenantInitializer initializer, ILogger<KotPrintQueue> log) : BackgroundService
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)];
    private readonly Channel<(string Tenant, int KotId, int Attempt)> _jobs = Channel.CreateUnbounded<(string, int, int)>();

    public void Enqueue(string tenantCode, int kotId) => _jobs.Writer.TryWrite((tenantCode, kotId, 0));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (tenantCode, kotId, attempt) in _jobs.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await PrintAsync(tenantCode, kotId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (attempt < Backoff.Length)
                {
                    log.LogWarning(ex, "KOT {KotId} of tenant {Tenant} print failed, retry {Attempt}", kotId, tenantCode, attempt + 1);
                    _ = Task.Delay(Backoff[attempt], stoppingToken).ContinueWith(_ => _jobs.Writer.TryWrite((tenantCode, kotId, attempt + 1)), TaskScheduler.Default);
                }
                else
                {
                    log.LogError(ex, "KOT {KotId} of tenant {Tenant} could not be printed after {Attempts} attempts", kotId, tenantCode, attempt + 1);
                }
            }
        }
    }

    private async Task PrintAsync(string tenantCode, int kotId, CancellationToken ct)
    {
        var tenant = await tenants.FindAsync(tenantCode, ct);
        if (tenant is not { IsActive: true }) return;
        await initializer.EnsureInitializedAsync(tenant, ct);
        await using var scope = scopes.CreateTenantScope(tenant);
        var db = scope.ServiceProvider.GetRequiredService<RbsDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var kot = await db.Kots.AsNoTracking().Include(k => k.KitchenStation).FirstOrDefaultAsync(k => k.KotId == kotId, ct);
        if (kot is null) return;
        var printer = await db.Printers.AsNoTracking()
            .FirstOrDefaultAsync(p => p.KitchenStationId == kot.KitchenStationId && p.IsActive && p.Address != null, ct);
        if (printer is null) return; // shown on the KDS only

        var dto = await LoadKotAsync(db, kotId, ct);
        var bytes = DocumentRenderer.KotEscPos(dto, clock.ToLocal(kot.CreatedAt), printer.PaperWidthMm == 58 ? 32 : 48);
        var parts = printer.Address!.Split(':');
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(parts[0], parts.Length > 1 ? int.Parse(parts[1]) : 9100, timeout.Token);
        await client.GetStream().WriteAsync(bytes, timeout.Token);
        await db.Kots.Where(k => k.KotId == kotId).ExecuteUpdateAsync(s => s.SetProperty(k => k.PrintedAt, clock.UtcNow), ct);
    }

    private static async Task<KotDto> LoadKotAsync(RbsDbContext db, int kotId, CancellationToken ct)
    {
        var k = await db.Kots.AsNoTracking()
            .Include(x => x.Order!).ThenInclude(o => o.Table)
            .Include(x => x.Order!).ThenInclude(o => o.Waiter)
            .Include(x => x.KitchenStation)
            .Include(x => x.Items).ThenInclude(i => i.MenuItem)
            .Include(x => x.VoidedItems).ThenInclude(i => i.MenuItem)
            .AsSplitQuery()
            .FirstAsync(x => x.KotId == kotId, ct);
        return new KotDto(k.KotId, k.KotNo, k.OrderId, k.Order!.OrderNo, k.Order.OrderType, k.Order.Table?.TableNo, k.Order.Waiter?.FullName,
            k.KitchenStation!.Code, k.KitchenStation.Name, k.Status, k.IsCancellation, k.CreatedAt, k.UpdatedAt,
            (k.IsCancellation ? k.VoidedItems : k.Items).Select(i => new KotItemDto(i.OrderItemId, i.MenuItem!.Name, i.Quantity, i.SpecialInstructions,
                i.Status == Domain.Enums.OrderItemStatus.Void)).ToList());
    }
}
