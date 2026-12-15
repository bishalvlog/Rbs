using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Shifts;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Tables;

/// <summary>Reservations with deposits, clash checks and no-shows (FR-TBL-04, 05; gap I7).</summary>
public sealed class ReservationService(
    IRbsDbContext db, ICurrentUser current, IClock clock, OutletService outlets, ShiftService shifts,
    PermissionService permissions, IRealtimeNotifier notifier)
{
    public async Task<IReadOnlyList<ReservationDto>> ListAsync(DateOnly date, CancellationToken ct)
    {
        var fromUtc = clock.ToUtc(date.ToDateTime(TimeOnly.MinValue));
        var toUtc = fromUtc.AddDays(1);
        return await Project(db.Reservations.AsNoTracking()
                .Where(r => r.OutletId == current.OutletId && r.ReservedFor >= fromUtc && r.ReservedFor < toUtc)
                .OrderBy(r => r.ReservedFor))
            .ToListAsync(ct);
    }

    public async Task<ReservationDto> GetAsync(int id, CancellationToken ct) =>
        await Project(db.Reservations.AsNoTracking().Where(r => r.ReservationId == id && r.OutletId == current.OutletId)).FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException("Reservation", id);

    private IQueryable<ReservationDto> Project(IQueryable<Reservation> q) => q.Select(r => new ReservationDto(
        r.ReservationId, r.CustomerId, r.Customer!.FullName, r.Customer.Phone, r.TableId, r.Table != null ? r.Table.TableNo : null,
        r.ReservedFor, r.PartySize, r.Status, r.AdvanceAmount, r.Notes,
        db.Orders.Where(o => o.ReservationId == r.ReservationId).Select(o => (int?)o.OrderId).FirstOrDefault()));

    public async Task<ReservationDto> CreateAsync(SaveReservationRequest r, CancellationToken ct)
    {
        await ValidateAsync(null, r, ct);
        var reservation = new Reservation
        {
            OutletId = current.OutletId, CustomerId = r.CustomerId, TableId = r.TableId, ReservedFor = r.ReservedFor.ToUniversalTime(),
            PartySize = r.PartySize, Notes = r.Notes, AdvanceAmount = Money.Round2(r.AdvanceAmount), Status = ReservationStatus.Booked,
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync(ct);
        if (reservation.AdvanceAmount > 0) await TakeDepositAsync(reservation, r.DepositMethod!.Value, r.DepositReference, ct);
        await tx.CommitAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { reservation.TableId });
        return await GetAsync(reservation.ReservationId, ct);
    }

    public async Task<ReservationDto> UpdateAsync(int id, SaveReservationRequest r, CancellationToken ct)
    {
        var reservation = await db.Reservations.FirstOrDefaultAsync(x => x.ReservationId == id && x.OutletId == current.OutletId, ct)
                          ?? throw new NotFoundException("Reservation", id);
        if (reservation.Status != ReservationStatus.Booked) throw new DomainException("Only a booked reservation can be edited.");
        await ValidateAsync(id, r, ct);
        var oldTable = reservation.TableId;
        reservation.CustomerId = r.CustomerId;
        reservation.TableId = r.TableId;
        reservation.ReservedFor = r.ReservedFor.ToUniversalTime();
        reservation.PartySize = r.PartySize;
        reservation.Notes = r.Notes;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var extra = Money.Round2(r.AdvanceAmount) - reservation.AdvanceAmount;
        if (extra < 0) throw new DomainException("A deposit cannot be reduced here. Cancel with a refund instead.");
        reservation.AdvanceAmount += extra;
        await db.SaveChangesAsync(ct);
        if (extra > 0)
        {
            if (r.DepositMethod is null) throw new DomainException("Choose how the extra deposit was paid.");
            await TakeDepositAsync(reservation, r.DepositMethod.Value, r.DepositReference, ct, extra);
        }
        await tx.CommitAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { reservation.TableId, OldTableId = oldTable });
        return await GetAsync(id, ct);
    }

    public async Task CancelAsync(int id, CancelReservationRequest r, CancellationToken ct)
    {
        var reservation = await db.Reservations.FirstOrDefaultAsync(x => x.ReservationId == id && x.OutletId == current.OutletId, ct)
                          ?? throw new NotFoundException("Reservation", id);
        if (reservation.Status != ReservationStatus.Booked) throw new DomainException("Only a booked reservation can be cancelled.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        reservation.Status = ReservationStatus.Cancelled;
        if (r.RefundDeposit && reservation.AdvanceAmount > 0)
        {
            await permissions.DemandAsync(Perm.BillRefund, ct);
            var shift = await shifts.RequireOpenShiftAsync(ct);
            var deposits = await db.Payments.Where(p => p.ReservationId == id && p.Kind == PaymentKind.Deposit && p.Status == PaymentStatus.Success).ToListAsync(ct);
            foreach (var d in deposits)
            {
                db.Payments.Add(new Payment
                {
                    OutletId = reservation.OutletId, ReservationId = id, CustomerId = reservation.CustomerId, ShiftId = shift.ShiftId,
                    Kind = PaymentKind.Refund, Method = d.Method, Amount = -d.Amount, ReferenceNo = d.ReferenceNo, PaidAt = clock.UtcNow,
                    ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
                });
            }
            Audit.Write(db, current, clock, "Refund", nameof(Reservation), id, newValues: new { reservation.AdvanceAmount });
            reservation.AdvanceAmount = 0;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { reservation.TableId });
    }

    /// <summary>Marks Booked reservations as NoShow once they are later than the outlet's no-show time (FR-TBL-05).</summary>
    public static async Task<int> MarkNoShowsAsync(IRbsDbContext db, DateTime utcNow, CancellationToken ct)
    {
        var settings = await db.OutletSettings.AsNoTracking().ToDictionaryAsync(s => s.OutletId, s => s.NoShowAfterMinutes, ct);
        var booked = await db.Reservations.Where(r => r.Status == ReservationStatus.Booked && r.ReservedFor < utcNow).ToListAsync(ct);
        var late = booked.Where(r => r.ReservedFor.AddMinutes(settings.GetValueOrDefault(r.OutletId, 30)) < utcNow).ToList();
        foreach (var r in late) r.Status = ReservationStatus.NoShow;
        if (late.Count > 0) await db.SaveChangesAsync(ct);
        return late.Count;
    }

    private async Task ValidateAsync(int? id, SaveReservationRequest r, CancellationToken ct)
    {
        if (!await db.Customers.AnyAsync(c => c.CustomerId == r.CustomerId, ct)) throw new DomainException("Customer not found.");
        var when = r.ReservedFor.ToUniversalTime();
        if (id is null && when < clock.UtcNow.AddMinutes(-5)) throw new DomainException("The reservation time is in the past.");
        if (r.TableId is null) return;
        var table = await db.Tables.FirstOrDefaultAsync(t => t.TableId == r.TableId && t.OutletId == current.OutletId, ct)
                    ?? throw new DomainException("Table not found.");
        if (table.Capacity < r.PartySize) throw new DomainException($"Table {table.TableNo} seats only {table.Capacity}.");
        var slot = (await outlets.GetSettingsAsync(current.OutletId, ct)).ReservationSlotMinutes;
        var from = when.AddMinutes(-slot);
        var to = when.AddMinutes(slot);
        var clash = await db.Reservations.Where(x => x.TableId == r.TableId && x.ReservationId != id
                && (x.Status == ReservationStatus.Booked || x.Status == ReservationStatus.Seated)
                && x.ReservedFor > from && x.ReservedFor < to)
            .Select(x => new { x.ReservedFor, x.Customer!.FullName }).FirstOrDefaultAsync(ct);
        if (clash is not null)
            throw new ConflictException($"Table {table.TableNo} is already booked at {clock.ToLocal(clash.ReservedFor):HH:mm} for {clash.FullName} (slot {slot} min).");
    }

    /// <summary>Records the deposit as a Payment of kind Deposit (gap I7); it is applied later as an Advance payment on the bill.</summary>
    private async Task TakeDepositAsync(Reservation reservation, PaymentMethod method, string? reference, CancellationToken ct, decimal? amount = null)
    {
        await permissions.DemandAsync(Perm.PaymentCreate, ct);
        var shift = await shifts.RequireOpenShiftAsync(ct);
        if (Customers.PaymentRules.NeedsReference(method) && string.IsNullOrWhiteSpace(reference))
            throw new DomainException("Enter the card or wallet reference number.");
        db.Payments.Add(new Payment
        {
            OutletId = reservation.OutletId, ReservationId = reservation.ReservationId, CustomerId = reservation.CustomerId,
            ShiftId = shift.ShiftId, Kind = PaymentKind.Deposit, Method = method, Amount = amount ?? reservation.AdvanceAmount,
            ReferenceNo = reference, PaidAt = clock.UtcNow, ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
        });
        await db.SaveChangesAsync(ct);
    }
}
