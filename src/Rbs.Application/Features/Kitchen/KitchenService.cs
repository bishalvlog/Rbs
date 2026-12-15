using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Kitchen;

public sealed record KotItemDto(int OrderItemId, string Name, decimal Quantity, string? SpecialInstructions, bool IsVoid);
public sealed record KotDto(int KotId, string KotNo, int OrderId, string OrderNo, OrderType OrderType, string? TableNo, string? WaiterName,
    string StationCode, string StationName, KotStatus Status, bool IsCancellation, DateTime CreatedAt, DateTime? UpdatedAt,
    IReadOnlyList<KotItemDto> Items);
public sealed record UpdateKotStatusRequest(KotStatus Status);

public sealed class UpdateKotStatusRequestValidator : AbstractValidator<UpdateKotStatusRequest>
{
    public UpdateKotStatusRequestValidator() =>
        RuleFor(x => x.Status).Must(s => s is KotStatus.Preparing or KotStatus.Ready or KotStatus.Served).WithMessage("Status must be Preparing, Ready or Served.");
}

/// <summary>Kitchen display (FR-ORD-05).</summary>
public sealed class KitchenService(IRbsDbContext db, ICurrentUser current, IClock clock, IRealtimeNotifier notifier)
{
    private IQueryable<Kot> Query() => db.Kots.AsNoTracking()
        .Include(k => k.Order!).ThenInclude(o => o.Table)
        .Include(k => k.Order!).ThenInclude(o => o.Waiter)
        .Include(k => k.KitchenStation)
        .Include(k => k.Items).ThenInclude(i => i.MenuItem)
        .Include(k => k.VoidedItems).ThenInclude(i => i.MenuItem)
        .AsSplitQuery();

    private static KotDto Map(Kot k) => new(k.KotId, k.KotNo, k.OrderId, k.Order!.OrderNo, k.Order.OrderType, k.Order.Table?.TableNo,
        k.Order.Waiter?.FullName, k.KitchenStation!.Code, k.KitchenStation.Name, k.Status, k.IsCancellation, k.CreatedAt, k.UpdatedAt,
        (k.IsCancellation ? k.VoidedItems : k.Items).OrderBy(i => i.OrderItemId)
            .Select(i => new KotItemDto(i.OrderItemId, i.MenuItem!.Name, i.Quantity, i.SpecialInstructions, i.Status == OrderItemStatus.Void)).ToList());

    public async Task<KotDto> GetAsync(int id, CancellationToken ct) =>
        Map(await Query().FirstOrDefaultAsync(k => k.KotId == id && k.OutletId == current.OutletId, ct) ?? throw new NotFoundException("KOT", id));

    /// <summary>Several KOTs in one load (in id order), instead of one GetAsync per KOT.</summary>
    public async Task<IReadOnlyList<KotDto>> GetManyAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        (await Query().Where(k => ids.Contains(k.KotId) && k.OutletId == current.OutletId).OrderBy(k => k.KotId).ToListAsync(ct))
        .Select(Map).ToList();

    /// <summary>Board for a station: KOTs from the last 24 hours that are not yet served (or the statuses asked for).</summary>
    public async Task<IReadOnlyList<KotDto>> BoardAsync(string? station, KotStatus[]? statuses, CancellationToken ct)
    {
        statuses = statuses is { Length: > 0 } ? statuses : [KotStatus.New, KotStatus.Preparing, KotStatus.Ready];
        var since = clock.UtcNow.AddHours(-24);
        var q = Query().Where(k => k.OutletId == current.OutletId && statuses.Contains(k.Status) && k.CreatedAt >= since);
        if (!string.IsNullOrWhiteSpace(station)) q = q.Where(k => k.KitchenStation!.Code == station);
        return (await q.OrderBy(k => k.CreatedAt).ToListAsync(ct)).Select(Map).ToList();
    }

    public async Task<IReadOnlyList<Outlets.KitchenStationDto>> StationsAsync(CancellationToken ct) =>
        await db.KitchenStations.AsNoTracking().Where(s => s.OutletId == current.OutletId && s.IsActive).OrderBy(s => s.Name)
            .Select(s => new Outlets.KitchenStationDto(s.KitchenStationId, s.Code, s.Name, s.IsActive)).ToListAsync(ct);

    /// <summary>Moves a KOT forward New → Preparing → Ready → Served; a cancellation KOT is acknowledged straight to Served.</summary>
    public async Task<KotDto> UpdateStatusAsync(int id, UpdateKotStatusRequest r, CancellationToken ct)
    {
        var kot = await db.Kots.Include(k => k.Items).FirstOrDefaultAsync(k => k.KotId == id && k.OutletId == current.OutletId, ct)
                  ?? throw new NotFoundException("KOT", id);
        if (kot.Status is KotStatus.Served or KotStatus.Cancelled) throw new DomainException("This KOT is already closed.");
        if (!kot.IsCancellation && r.Status <= kot.Status) throw new DomainException($"The KOT is already {kot.Status}.");
        kot.Status = r.Status;
        var itemStatus = r.Status switch
        {
            KotStatus.Ready => OrderItemStatus.Ready,
            KotStatus.Served => OrderItemStatus.Served,
            _ => OrderItemStatus.Sent,
        };
        foreach (var item in kot.Items.Where(i => i.Status != OrderItemStatus.Void)) item.Status = itemStatus;
        kot.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        var dto = await GetAsync(id, ct);
        await notifier.KotStatusChanged(current.OutletId, dto.StationCode, dto);
        return dto;
    }

    public async Task MarkPrintedAsync(int id, CancellationToken ct)
    {
        await db.Kots.Where(k => k.KotId == id).ExecuteUpdateAsync(s => s.SetProperty(k => k.PrintedAt, clock.UtcNow), ct);
    }
}
