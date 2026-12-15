using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Billing;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Tables;

/// <summary>Floor plan and table setup (FR-TBL-01, 02).</summary>
public sealed class TableService(IRbsDbContext db, ICurrentUser current, IClock clock, OutletService outlets, IRealtimeNotifier notifier)
{
    /// <summary>A Booked reservation shows its table as Reserved from this long before arrival.</summary>
    public static readonly TimeSpan ReservedHoldWindow = TimeSpan.FromMinutes(60);

    public async Task<IReadOnlyList<TableDto>> FloorPlanAsync(CancellationToken ct)
    {
        var outletId = current.OutletId;
        var settings = await outlets.GetSettingsAsync(outletId, ct);
        var rates = new BillRates(settings.ServiceChargeRate, settings.VatRate);
        var now = clock.UtcNow;

        var tables = await db.Tables.AsNoTracking().Where(t => t.OutletId == outletId)
            .OrderBy(t => t.Area).ThenBy(t => t.SortOrder).ThenBy(t => t.TableNo).ToListAsync(ct);
        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.OutletId == outletId && o.TableId != null && (o.Status == OrderStatus.Open || o.Status == OrderStatus.Billed))
            .Select(o => new
            {
                o.OrderId, o.OrderNo, o.TableId, o.GuestCount, o.OrderedAt, o.BillRequestedAt,
                Lines = o.Items.Where(i => i.Status != OrderItemStatus.Void)
                    .Select(i => new { i.LineTotal, i.MenuItem!.IsServiceChargeable, i.MenuItem.TaxId }).ToList(),
                ReadyKots = o.Kots.Count(k => k.Status == KotStatus.Ready && !k.IsCancellation),
            }).ToListAsync(ct);
        var windowEnd = now + ReservedHoldWindow;
        var noShowCutoff = now.AddMinutes(-settings.NoShowAfterMinutes);
        var reservations = await db.Reservations.AsNoTracking()
            .Where(r => r.OutletId == outletId && r.TableId != null && r.Status == ReservationStatus.Booked
                        && r.ReservedFor >= noShowCutoff && r.ReservedFor <= now.AddDays(1))
            .OrderBy(r => r.ReservedFor)
            .Select(r => new { r.TableId, Info = new TableReservationInfo(r.ReservationId, r.ReservedFor, r.Customer!.FullName, r.PartySize) })
            .ToListAsync(ct);

        return tables.Select(t =>
        {
            var o = orders.FirstOrDefault(x => x.TableId == t.TableId);
            var res = reservations.FirstOrDefault(r => r.TableId == t.TableId)?.Info;
            decimal? total = null;
            if (o is not null)
                total = BillCalculator.Calculate(o.Lines.Select(l => new BillLine(l.LineTotal, 0, l.IsServiceChargeable, l.TaxId)).ToList(), 0, rates).GrandTotal;
            var status = t.Status;
            if (status == TableStatus.Available && res is not null && res.ReservedFor <= windowEnd) status = TableStatus.Reserved;
            return new TableDto(t.TableId, t.TableNo, t.Area, t.Capacity, status, t.SortOrder, t.StatusChangedAt,
                o?.OrderId, o?.OrderNo, o?.GuestCount, total, o?.OrderedAt, o?.BillRequestedAt is not null, o?.ReadyKots ?? 0, res);
        }).ToList();
    }

    public async Task<TableDto> SaveAsync(int? id, SaveTableRequest r, CancellationToken ct)
    {
        var no = r.TableNo.Trim();
        if (await db.Tables.AnyAsync(t => t.OutletId == current.OutletId && t.TableNo == no && t.TableId != id, ct))
            throw new ConflictException($"Table {no} already exists.");
        var table = id is null
            ? db.Tables.Add(new DiningTable { OutletId = current.OutletId, Status = TableStatus.Available, StatusChangedAt = clock.UtcNow }).Entity
            : await FindAsync(id.Value, ct);
        table.TableNo = no;
        table.Area = r.Area.Trim();
        table.Capacity = r.Capacity;
        table.SortOrder = r.SortOrder;
        await db.SaveChangesAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { table.TableId, table.Status });
        return (await FloorPlanAsync(ct)).First(t => t.TableId == table.TableId);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var table = await FindAsync(id, ct);
        if (await db.Orders.AnyAsync(o => o.TableId == id && (o.Status == OrderStatus.Open || o.Status == OrderStatus.Billed), ct))
            throw new DomainException("This table has an open order.");
        table.IsDeleted = true;
        await db.SaveChangesAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { table.TableId, Deleted = true });
    }

    /// <summary>Mark cleaned (Cleaning → Available) or put a free table into Cleaning.</summary>
    public async Task SetStatusAsync(int id, SetTableStatusRequest r, CancellationToken ct)
    {
        var table = await FindAsync(id, ct);
        if (table.Status == TableStatus.Occupied) throw new DomainException("The table has an open order.");
        table.Status = r.Status;
        table.StatusChangedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { table.TableId, table.Status });
    }

    private async Task<DiningTable> FindAsync(int id, CancellationToken ct) =>
        await db.Tables.FirstOrDefaultAsync(t => t.TableId == id && t.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Table", id);
}
