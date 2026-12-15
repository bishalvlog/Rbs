using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Billing;
using Rbs.Application.Common;
using Rbs.Application.Features.Kitchen;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Shifts;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Orders;

/// <summary>Orders, order lines, KOTs, voids, transfer and merge (FR-ORD-01..06, FR-TBL-03).</summary>
public sealed class OrderService(
    IRbsDbContext db, ICurrentUser current, IClock clock, ISequenceService sequences, ShiftService shifts,
    PermissionService permissions, OutletService outlets, KitchenService kitchen, IRealtimeNotifier notifier, IKotPrintQueue printQueue)
{
    public async Task<OrderDto> GetAsync(int id, CancellationToken ct)
    {
        var o = await db.Orders.AsNoTracking()
            .Include(x => x.Table).Include(x => x.Customer).Include(x => x.Waiter)
            .Include(x => x.Items).ThenInclude(i => i.MenuItem).ThenInclude(m => m!.KitchenStation)
            .Include(x => x.Items).ThenInclude(i => i.Kot)
            .Include(x => x.Kots).ThenInclude(k => k.KitchenStation)
            .Include(x => x.Bills)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.OrderId == id && x.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Order", id);
        var itemIds = o.Items.Select(i => i.OrderItemId).ToList();
        var billed = await db.BillItems.AsNoTracking()
            .Where(b => itemIds.Contains(b.OrderItemId) && b.Bill!.Status != BillStatus.Void)
            .GroupBy(b => b.OrderItemId).Select(g => new { g.Key, Qty = g.Sum(b => b.Quantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var deposit = o.ReservationId is null ? 0 : await DepositAvailableAsync(o.ReservationId.Value, ct);
        return new OrderDto(o.OrderId, o.OrderNo, o.BusinessDate, o.OrderType, o.TableId, o.Table?.TableNo, o.CustomerId, o.Customer?.FullName,
            o.WaiterId, o.Waiter?.FullName, o.GuestCount, o.Status, o.OrderedAt, o.Notes, o.BillRequestedAt, o.ReservationId, deposit,
            o.Items.OrderBy(i => i.OrderItemId).Select(i => new OrderItemDto(i.OrderItemId, i.MenuItemId, i.MenuItem!.Code, i.MenuItem.Name,
                i.MenuItem.KitchenStation!.Code, i.Quantity, i.UnitPrice, i.LineTotal, i.SpecialInstructions, i.Status, i.KotId, i.Kot?.KotNo,
                i.VoidReason, i.MenuItem.IsServiceChargeable, i.MenuItem.TaxId, billed.GetValueOrDefault(i.OrderItemId))).ToList(),
            o.Kots.OrderBy(k => k.KotId).Select(k => new OrderKotDto(k.KotId, k.KotNo, k.KitchenStation!.Code, k.Status, k.IsCancellation, k.CreatedAt)).ToList(),
            o.Bills.OrderBy(b => b.BillId).Select(b => new OrderBillDto(b.BillId, b.InvoiceNo, b.GrandTotal, b.PaidAmount, b.Status)).ToList(),
            Convert.ToBase64String(o.RowVersion));
    }

    /// <summary>Deposit still available to apply as an Advance payment (gap I7).</summary>
    public async Task<decimal> DepositAvailableAsync(int reservationId, CancellationToken ct)
    {
        // deposits + deposit refunds (negative) - advance applied to bills - advance reversed by a bill void (negative)
        var available = await db.Payments
            .Where(p => p.ReservationId == reservationId && p.Status == PaymentStatus.Success)
            .SumAsync(p => (decimal?)(
                p.Kind == PaymentKind.Deposit ? p.Amount
                : p.Kind == PaymentKind.Refund && p.BillId == null ? p.Amount
                : p.Method == PaymentMethod.Advance ? -p.Amount
                : 0), ct) ?? 0;
        return Math.Max(0, available);
    }

    public async Task<IReadOnlyList<OrderSummaryDto>> ListAsync(OrderStatus[]? statuses, OrderType? type, CancellationToken ct)
    {
        statuses = statuses is { Length: > 0 } ? statuses : [OrderStatus.Open, OrderStatus.Billed];
        var settings = await outlets.GetSettingsAsync(current.OutletId, ct);
        var rates = new BillRates(settings.ServiceChargeRate, settings.VatRate);
        var q = db.Orders.AsNoTracking().Where(o => o.OutletId == current.OutletId && statuses.Contains(o.Status));
        if (type.HasValue) q = q.Where(o => o.OrderType == type);
        if (statuses.Any(s => s is OrderStatus.Closed or OrderStatus.Cancelled))
            q = q.Where(o => o.OrderedAt >= clock.UtcNow.AddDays(-2));
        var rows = await q.OrderBy(o => o.BillRequestedAt == null).ThenBy(o => o.OrderedAt)
            .Select(o => new
            {
                o.OrderId, o.OrderNo, o.OrderType, TableNo = o.Table != null ? o.Table.TableNo : null,
                WaiterName = o.Waiter != null ? o.Waiter.FullName : null, CustomerName = o.Customer != null ? o.Customer.FullName : null,
                o.GuestCount, o.Status, o.OrderedAt, o.BillRequestedAt,
                Lines = o.Items.Where(i => i.Status != OrderItemStatus.Void)
                    .Select(i => new { i.LineTotal, i.Status, i.MenuItem!.IsServiceChargeable, i.MenuItem.TaxId }).ToList(),
            }).ToListAsync(ct);
        return rows.Select(o => new OrderSummaryDto(o.OrderId, o.OrderNo, o.OrderType, o.TableNo, o.WaiterName, o.CustomerName, o.GuestCount,
            o.Status, o.OrderedAt, o.BillRequestedAt, o.Lines.Count, o.Lines.Sum(l => l.LineTotal),
            BillCalculator.Calculate(o.Lines.Select(l => new BillLine(l.LineTotal, 0, l.IsServiceChargeable, l.TaxId)).ToList(), 0, rates).GrandTotal,
            o.Lines.Count(l => l.Status == OrderItemStatus.Pending))).ToList();
    }

    public async Task<OrderDto> OpenAsync(OpenOrderRequest r, CancellationToken ct)
    {
        if (r.ClientId.HasValue)
        {
            var existing = await db.Orders.Where(o => o.ClientId == r.ClientId && o.OutletId == current.OutletId).Select(o => (int?)o.OrderId).FirstOrDefaultAsync(ct);
            if (existing.HasValue) return await GetAsync(existing.Value, ct); // replayed offline request
        }
        var shift = await shifts.RequireOutletShiftAsync(ct);
        var now = clock.UtcNow;
        var today = clock.Today;
        DiningTable? table = null;
        Reservation? reservation = null;
        if (r.TableId.HasValue)
        {
            table = await db.Tables.FirstOrDefaultAsync(t => t.TableId == r.TableId && t.OutletId == current.OutletId, ct) ?? throw new DomainException("Table not found.");
            if (table.Status == TableStatus.Occupied) throw new ConflictException($"Table {table.TableNo} already has an open order.");
            if (table.Status == TableStatus.Cleaning) throw new DomainException($"Table {table.TableNo} is being cleaned. Mark it cleaned first.");
        }
        if (r.ReservationId.HasValue)
        {
            reservation = await db.Reservations.FirstOrDefaultAsync(x => x.ReservationId == r.ReservationId && x.OutletId == current.OutletId, ct)
                          ?? throw new DomainException("Reservation not found.");
            if (reservation.Status != ReservationStatus.Booked) throw new DomainException("This reservation is not open for seating.");
        }
        if (r.CustomerId.HasValue && !await db.Customers.AnyAsync(c => c.CustomerId == r.CustomerId, ct)) throw new DomainException("Customer not found.");
        var waiterId = await db.Users.Where(u => u.UserId == current.UserId).Select(u => u.StaffId).FirstOrDefaultAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var no = await sequences.NextAsync(current.OutletId, SequenceKeys.Order, today.ToString("yyyyMMdd"), ct);
        var order = new Order
        {
            OutletId = current.OutletId, OrderNo = no.ToString("D4"), BusinessDate = today, OrderType = r.OrderType, TableId = r.TableId,
            CustomerId = r.CustomerId ?? reservation?.CustomerId, WaiterId = waiterId, ShiftId = shift.ShiftId, ReservationId = r.ReservationId,
            GuestCount = r.OrderType == OrderType.DineIn ? r.GuestCount : (byte)Math.Max((int)r.GuestCount, 0), Status = OrderStatus.Open,
            OrderedAt = now, Notes = r.Notes, ClientId = r.ClientId,
        };
        db.Orders.Add(order);
        if (table is not null)
        {
            table.Status = TableStatus.Occupied;
            table.StatusChangedAt = now;
        }
        if (reservation is not null) reservation.Status = ReservationStatus.Seated;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (table is not null) await notifier.TableStatusChanged(current.OutletId, new { table.TableId, table.Status, order.OrderId });
        return await GetAsync(order.OrderId, ct);
    }

    public async Task<OrderDto> UpdateAsync(int id, UpdateOrderRequest r, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, r.RowVersion, ct);
        if (r.CustomerId.HasValue && !await db.Customers.AnyAsync(c => c.CustomerId == r.CustomerId, ct)) throw new DomainException("Customer not found.");
        order.GuestCount = r.GuestCount;
        order.CustomerId = r.CustomerId;
        order.Notes = r.Notes;
        order.Touch(clock.UtcNow);
        await SaveAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Adds lines as Pending with a price snapshot (FR-ORD-02, FR-MNU-04). Unavailable items are refused (FR-MNU-02).</summary>
    public async Task<OrderDto> AddItemsAsync(int id, AddItemsRequest r, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, r.RowVersion, ct);
        var clientIds = r.Items.Where(i => i.ClientLineId.HasValue).Select(i => i.ClientLineId).ToList();
        var already = clientIds.Count == 0 ? [] : await db.OrderItems.Where(i => i.OrderId == id && clientIds.Contains(i.ClientLineId))
            .Select(i => i.ClientLineId).ToListAsync(ct);
        var lines = r.Items.Where(i => i.ClientLineId is null || !already.Contains(i.ClientLineId)).ToList();
        if (lines.Count == 0) return await GetAsync(id, ct);

        var menuIds = lines.Select(l => l.MenuItemId).Distinct().ToList();
        var menu = await db.MenuItems.Where(m => menuIds.Contains(m.MenuItemId) && m.Category!.OutletId == current.OutletId)
            .ToDictionaryAsync(m => m.MenuItemId, ct);
        foreach (var l in lines)
        {
            if (!menu.TryGetValue(l.MenuItemId, out var m)) throw new DomainException($"Menu item {l.MenuItemId} not found.");
            if (!m.IsAvailable) throw new DomainException($"{m.Name} is unavailable (86).");
            db.OrderItems.Add(new OrderItem
            {
                OrderId = id, MenuItemId = m.MenuItemId, Quantity = l.Quantity, UnitPrice = m.Price, LineTotal = Money.Round2(l.Quantity * m.Price),
                SpecialInstructions = string.IsNullOrWhiteSpace(l.SpecialInstructions) ? null : l.SpecialInstructions.Trim(),
                Status = OrderItemStatus.Pending, ClientLineId = l.ClientLineId,
            });
        }
        order.Touch(clock.UtcNow);
        await SaveAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { order.TableId, order.OrderId });
        return await GetAsync(id, ct);
    }

    /// <summary>Sends pending lines to the kitchen: one KOT per station (FR-ORD-03), new items only (FR-ORD-04).</summary>
    public async Task<OrderDto> SendKotAsync(int id, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, null, ct);
        var pending = await db.OrderItems.Include(i => i.MenuItem).ThenInclude(m => m!.KitchenStation)
            .Where(i => i.OrderId == id && i.Status == OrderItemStatus.Pending).ToListAsync(ct);
        if (pending.Count == 0) return await GetAsync(id, ct);
        var today = clock.Today;
        var kots = new List<Kot>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var stations = pending.GroupBy(i => i.MenuItem!.KitchenStationId).ToList();
            // one round trip for the KOT numbers of all stations, not one per station
            var no = await sequences.NextBlockAsync(current.OutletId, SequenceKeys.Kot, today.ToString("yyyyMMdd"), stations.Count, ct) - 1;
            foreach (var group in stations)
            {
                no++;
                var kot = new Kot
                {
                    OrderId = id, OutletId = current.OutletId, KotNo = no.ToString(), BusinessDate = today, KitchenStationId = group.Key,
                    Status = KotStatus.New, CreatedByUserId = current.UserId,
                };
                foreach (var item in group)
                {
                    item.Status = OrderItemStatus.Sent;
                    kot.Items.Add(item);
                }
                db.Kots.Add(kot);
                kots.Add(kot);
            }
            order.Touch(clock.UtcNow);
            await SaveAsync(ct);
            await tx.CommitAsync(ct);
        }
        // one load for all new KOTs, not one per station
        foreach (var dto in await kitchen.GetManyAsync(kots.Select(k => k.KotId).ToList(), ct))
        {
            await notifier.KotCreated(current.OutletId, dto.StationCode, dto);
            printQueue.Enqueue(dto.KotId);
        }
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Voids a line. Lines not yet sent are simply removed by the waiter; lines already sent need a reason and order.void
    /// or a manager PIN, and print a cancellation KOT (FR-ORD-06).
    /// </summary>
    public async Task<OrderDto> VoidItemAsync(int id, int itemId, VoidItemRequest r, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, null, ct);
        var item = await db.OrderItems.Include(i => i.MenuItem).FirstOrDefaultAsync(i => i.OrderItemId == itemId && i.OrderId == id, ct)
                   ?? throw new NotFoundException("Order item", itemId);
        if (item.Status == OrderItemStatus.Void) throw new DomainException("The item is already void.");
        Kot? cancelKot = null;
        if (item.Status == OrderItemStatus.Pending)
        {
            item.Status = OrderItemStatus.Void;
            item.VoidReason = string.IsNullOrWhiteSpace(r.Reason) ? "Removed before KOT" : r.Reason.Trim();
            item.VoidedByUserId = current.UserId;
            order.Touch(clock.UtcNow);
            await SaveAsync(ct);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(r.Reason)) throw new FluentValidation.ValidationException(
                [new FluentValidation.Results.ValidationFailure(nameof(r.Reason), "A reason is required to void an item sent to the kitchen.")]);
            await permissions.DemandAsync(Perm.OrderVoid, ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var today = clock.Today;
            var no = await sequences.NextAsync(current.OutletId, SequenceKeys.Kot, today.ToString("yyyyMMdd"), ct);
            cancelKot = new Kot
            {
                OrderId = id, OutletId = current.OutletId, KotNo = no.ToString(), BusinessDate = today, KitchenStationId = item.MenuItem!.KitchenStationId,
                Status = KotStatus.New, IsCancellation = true, CreatedByUserId = current.UserId,
            };
            cancelKot.VoidedItems.Add(item);
            db.Kots.Add(cancelKot);
            item.Status = OrderItemStatus.Void;
            item.VoidReason = r.Reason.Trim();
            item.VoidedByUserId = current.ApprovedByUserId ?? current.UserId;
            order.Touch(clock.UtcNow);
            Audit.Write(db, current, clock, "Void", nameof(OrderItem), itemId,
                oldValues: new { item.MenuItem.Name, item.Quantity, item.LineTotal }, newValues: new { Reason = item.VoidReason });
            await SaveAsync(ct);
            await tx.CommitAsync(ct);
        }
        if (cancelKot is not null)
        {
            var dto = await kitchen.GetAsync(cancelKot.KotId, ct);
            await notifier.KotCancelled(current.OutletId, dto.StationCode, dto);
            printQueue.Enqueue(cancelKot.KotId);
        }
        await notifier.TableStatusChanged(current.OutletId, new { order.TableId, order.OrderId });
        return await GetAsync(id, ct);
    }

    public async Task<OrderDto> RequestBillAsync(int id, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, null, ct);
        if (!await db.OrderItems.AnyAsync(i => i.OrderId == id && i.Status != OrderItemStatus.Void, ct)) throw new DomainException("The order has no items.");
        order.BillRequestedAt ??= clock.UtcNow;
        order.Touch(clock.UtcNow);
        await SaveAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { order.TableId, order.OrderId, BillRequested = true });
        return await GetAsync(id, ct);
    }

    /// <summary>Moves an order to a free table (FR-TBL-03).</summary>
    public async Task<OrderDto> TransferAsync(int id, TransferOrderRequest r, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, null, ct);
        if (order.OrderType != OrderType.DineIn) throw new DomainException("Only dine-in orders can move tables.");
        if (order.TableId == r.TableId) throw new DomainException("The order is already on that table.");
        var target = await db.Tables.FirstOrDefaultAsync(t => t.TableId == r.TableId && t.OutletId == current.OutletId, ct) ?? throw new DomainException("Table not found.");
        if (target.Status != TableStatus.Available) throw new ConflictException($"Table {target.TableNo} is not free.");
        var source = await db.Tables.FirstAsync(t => t.TableId == order.TableId, ct);
        var now = clock.UtcNow;
        source.Status = TableStatus.Cleaning;
        source.StatusChangedAt = now;
        target.Status = TableStatus.Occupied;
        target.StatusChangedAt = now;
        order.TableId = target.TableId;
        order.Touch(now);
        Audit.Write(db, current, clock, "Transfer", nameof(Order), id, new { TableId = source.TableId }, new { TableId = target.TableId });
        await SaveAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { source.TableId, source.Status });
        await notifier.TableStatusChanged(current.OutletId, new { target.TableId, target.Status });
        return await GetAsync(id, ct);
    }

    /// <summary>Merges another open order into this one (joined tables, FR-TBL-03 and FR-BIL-04).</summary>
    public async Task<OrderDto> MergeAsync(int id, MergeOrderRequest r, CancellationToken ct)
    {
        if (id == r.SourceOrderId) throw new DomainException("Choose a different order to merge.");
        var target = await FindOpenAsync(id, null, ct);
        var source = await db.Orders.Include(o => o.Items).Include(o => o.Kots)
            .FirstOrDefaultAsync(o => o.OrderId == r.SourceOrderId && o.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Order", r.SourceOrderId);
        if (source.Status != OrderStatus.Open) throw new DomainException("Only open orders can be merged.");
        var now = clock.UtcNow;
        foreach (var item in source.Items) item.OrderId = target.OrderId;
        foreach (var kot in source.Kots) kot.OrderId = target.OrderId;
        target.GuestCount = (byte)Math.Min(255, target.GuestCount + source.GuestCount);
        target.Touch(now);
        source.Status = OrderStatus.Cancelled;
        source.Notes = $"Merged into order {target.OrderNo}";
        source.Touch(now);
        DiningTable? freed = null;
        if (source.TableId.HasValue)
        {
            freed = await db.Tables.FirstAsync(t => t.TableId == source.TableId, ct);
            freed.Status = TableStatus.Cleaning;
            freed.StatusChangedAt = now;
        }
        Audit.Write(db, current, clock, "Merge", nameof(Order), id, newValues: new { MergedOrderId = source.OrderId });
        await SaveAsync(ct);
        if (freed is not null) await notifier.TableStatusChanged(current.OutletId, new { freed.TableId, freed.Status });
        await notifier.TableStatusChanged(current.OutletId, new { target.TableId, target.OrderId });
        return await GetAsync(id, ct);
    }

    /// <summary>Cancels an order that never reached the kitchen.</summary>
    public async Task CancelAsync(int id, CancelOrderRequest r, CancellationToken ct)
    {
        var order = await FindOpenAsync(id, null, ct);
        if (await db.OrderItems.AnyAsync(i => i.OrderId == id && i.Status != OrderItemStatus.Pending && i.Status != OrderItemStatus.Void, ct))
            throw new DomainException("Items were already sent to the kitchen. Void them first.");
        var now = clock.UtcNow;
        await db.OrderItems.Where(i => i.OrderId == id && i.Status == OrderItemStatus.Pending).ForEachAsync(i =>
        {
            i.Status = OrderItemStatus.Void;
            i.VoidReason = "Order cancelled";
        }, ct);
        order.Status = OrderStatus.Cancelled;
        order.Notes = r.Reason;
        order.Touch(now);
        if (order.TableId.HasValue)
        {
            var table = await db.Tables.FirstAsync(t => t.TableId == order.TableId, ct);
            table.Status = TableStatus.Available;
            table.StatusChangedAt = now;
        }
        if (order.ReservationId.HasValue)
        {
            var res = await db.Reservations.FirstAsync(x => x.ReservationId == order.ReservationId, ct);
            res.Status = ReservationStatus.Booked;
        }
        await SaveAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { order.TableId, Status = TableStatus.Available });
    }

    private async Task<Order> FindOpenAsync(int id, string? rowVersion, CancellationToken ct)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.OrderId == id && o.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Order", id);
        if (!string.IsNullOrEmpty(rowVersion)) db.SetOriginalRowVersion(order, Convert.FromBase64String(rowVersion));
        if (order.Status != OrderStatus.Open)
            throw new DomainException(order.Status == OrderStatus.Billed ? "The order is billed. Void the bill to change it." : "The order is closed.");
        return order;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This order was changed by someone else."); }
    }
}
