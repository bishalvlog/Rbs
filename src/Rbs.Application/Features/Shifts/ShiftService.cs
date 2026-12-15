using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Shifts;

/// <summary>Cashier shifts, X and Z reports (FR-STF-02..04, gap I10).</summary>
public sealed class ShiftService(IRbsDbContext db, ICurrentUser current, IClock clock)
{
    public const string ShiftRequiredCode = "shift.required";

    /// <summary>The current user's open shift; payments need one (FR-STF-02).</summary>
    public async Task<Shift> RequireOpenShiftAsync(CancellationToken ct) =>
        await db.Shifts.FirstOrDefaultAsync(s => s.UserId == current.UserId && s.OutletId == current.OutletId && s.Status == ShiftStatus.Open, ct)
        ?? throw new DomainException("Open a shift first.", ShiftRequiredCode);

    /// <summary>Any open shift at the outlet; orders and bills belong to it when the user has none of their own.</summary>
    public async Task<Shift> RequireOutletShiftAsync(CancellationToken ct) =>
        await db.Shifts.Where(s => s.OutletId == current.OutletId && s.Status == ShiftStatus.Open)
            .OrderBy(s => s.UserId == current.UserId ? 0 : 1).ThenBy(s => s.OpenedAt).FirstOrDefaultAsync(ct)
        ?? throw new DomainException("No cashier shift is open at this outlet. A cashier must open a shift first.", ShiftRequiredCode);

    private IQueryable<ShiftDto> Project(IQueryable<Shift> q) => q.Select(s => new ShiftDto(
        s.ShiftId, s.UserId, s.User!.Staff != null ? s.User.Staff.FullName : s.User.Username, s.OpenedAt, s.ClosedAt, s.OpeningCash,
        s.ExpectedCash, s.ClosingCash, s.CashDifference, s.Status,
        db.Users.Where(u => u.UserId == s.ClosedByUserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault()));

    public async Task<ShiftDto?> CurrentAsync(CancellationToken ct) =>
        await Project(db.Shifts.AsNoTracking().Where(s => s.UserId == current.UserId && s.OutletId == current.OutletId && s.Status == ShiftStatus.Open))
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ShiftDto>> ListAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var f = clock.ToUtc(from.ToDateTime(TimeOnly.MinValue));
        var t = clock.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
        return await Project(db.Shifts.AsNoTracking()
            .Where(s => s.OutletId == current.OutletId && ((s.OpenedAt >= f && s.OpenedAt < t) || s.Status == ShiftStatus.Open))
            .OrderByDescending(s => s.OpenedAt)).ToListAsync(ct);
    }

    public async Task<ShiftDto> OpenAsync(OpenShiftRequest r, CancellationToken ct)
    {
        if (await db.Shifts.AnyAsync(s => s.UserId == current.UserId && s.Status == ShiftStatus.Open, ct))
            throw new DomainException("You already have an open shift.");
        var shift = new Shift
        {
            OutletId = current.OutletId, UserId = current.UserId, OpenedAt = clock.UtcNow, OpeningCash = Money.Round2(r.OpeningCash),
            ExpectedCash = Money.Round2(r.OpeningCash), Status = ShiftStatus.Open,
        };
        db.Shifts.Add(shift);
        await db.SaveChangesAsync(ct);
        return (await Project(db.Shifts.AsNoTracking().Where(s => s.ShiftId == shift.ShiftId)).FirstAsync(ct));
    }

    public async Task<ShiftReportDto> CloseAsync(int id, CloseShiftRequest r, CancellationToken ct)
    {
        var shift = await db.Shifts.Include(s => s.Totals).FirstOrDefaultAsync(s => s.ShiftId == id && s.OutletId == current.OutletId, ct)
                    ?? throw new NotFoundException("Shift", id);
        if (shift.Status == ShiftStatus.Closed) throw new DomainException("The shift is already closed.");

        var expected = await ExpectedByMethodAsync(shift, ct);
        var counted = r.Counted.ToDictionary(c => c.Method, c => Money.Round2(c.Amount));
        foreach (var method in expected.Keys.Union(counted.Keys))
        {
            var exp = expected.GetValueOrDefault(method);
            var cnt = counted.TryGetValue(method, out var c) ? c : exp;
            shift.Totals.Add(new ShiftTotal { Method = method, Expected = exp, Counted = cnt, Difference = cnt - exp });
        }
        var now = clock.UtcNow;
        shift.ExpectedCash = expected.GetValueOrDefault(PaymentMethod.Cash);
        shift.ClosingCash = counted[PaymentMethod.Cash];
        shift.CashDifference = shift.ClosingCash - shift.ExpectedCash;
        shift.ClosedAt = now;
        shift.ClosedByUserId = current.UserId;
        shift.Status = ShiftStatus.Closed;
        var report = await BuildReportAsync(shift, "Z", ct);
        shift.ZReportSnapshot = JsonSerializer.Serialize(report);
        Audit.Write(db, current, clock, "CloseShift", nameof(Shift), id, newValues: new { shift.ExpectedCash, shift.ClosingCash, shift.CashDifference });
        await db.SaveChangesAsync(ct);
        return report;
    }

    /// <summary>X = live mid-shift report; Z = the frozen end-of-shift report.</summary>
    public async Task<ShiftReportDto> ReportAsync(int id, string type, CancellationToken ct)
    {
        var shift = await db.Shifts.AsNoTracking().Include(s => s.Totals).FirstOrDefaultAsync(s => s.ShiftId == id && s.OutletId == current.OutletId, ct)
                    ?? throw new NotFoundException("Shift", id);
        if (type.Equals("Z", StringComparison.OrdinalIgnoreCase))
        {
            if (shift.Status != ShiftStatus.Closed || shift.ZReportSnapshot is null) throw new DomainException("A Z-report is available after the shift is closed.");
            return JsonSerializer.Deserialize<ShiftReportDto>(shift.ZReportSnapshot)!;
        }
        if (!type.Equals("X", StringComparison.OrdinalIgnoreCase)) throw new DomainException("Report type must be X or Z.");
        return await BuildReportAsync(shift, "X", ct);
    }

    /// <summary>Expected amount per payment method: payments, deposits, settlements and refunds of the shift; cash adds the opening float.</summary>
    private async Task<Dictionary<PaymentMethod, decimal>> ExpectedByMethodAsync(Shift shift, CancellationToken ct)
    {
        var rows = await db.Payments.AsNoTracking()
            .Where(p => p.ShiftId == shift.ShiftId && p.Status == PaymentStatus.Success)
            .GroupBy(p => p.Method)
            .Select(g => new { Method = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToListAsync(ct);
        var result = rows.ToDictionary(r => r.Method, r => r.Amount);
        result[PaymentMethod.Cash] = result.GetValueOrDefault(PaymentMethod.Cash) + shift.OpeningCash;
        return result;
    }

    private async Task<ShiftReportDto> BuildReportAsync(Shift shift, string type, CancellationToken ct)
    {
        var cashier = await db.Users.AsNoTracking().Where(u => u.UserId == shift.UserId)
            .Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstAsync(ct);
        var outlet = await db.Outlets.AsNoTracking().Where(o => o.OutletId == shift.OutletId).Select(o => o.Name).FirstAsync(ct);
        List<ShiftMethodLine> methods;
        if (shift.Totals.Count > 0)
            methods = shift.Totals.OrderBy(t => t.Method).Select(t => new ShiftMethodLine(t.Method, t.Expected, t.Counted, t.Difference)).ToList();
        else
            methods = (await ExpectedByMethodAsync(shift, ct)).OrderBy(k => k.Key).Select(k => new ShiftMethodLine(k.Key, k.Value, null, null)).ToList();

        var bills = db.Bills.AsNoTracking().Where(b => b.ShiftId == shift.ShiftId);
        var live = bills.Where(b => b.Status != BillStatus.Void);
        var agg = await live.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(), Gross = g.Sum(b => b.SubTotal), Disc = g.Sum(b => b.DiscountAmount), Sc = g.Sum(b => b.ServiceCharge),
            Vat = g.Sum(b => b.VatAmount), Net = g.Sum(b => b.GrandTotal),
        }).FirstOrDefaultAsync(ct);
        var voids = await bills.Where(b => b.Status == BillStatus.Void).GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Total = g.Sum(b => b.GrandTotal) }).FirstOrDefaultAsync(ct);
        var pays = db.Payments.AsNoTracking().Where(p => p.ShiftId == shift.ShiftId && p.Status == PaymentStatus.Success);
        var refunds = await pays.Where(p => p.Kind == PaymentKind.Refund).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var deposits = await pays.Where(p => p.Kind == PaymentKind.Deposit).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var settlements = await pays.Where(p => p.Kind == PaymentKind.CreditSettlement).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;

        return new ShiftReportDto(type, shift.ShiftId, outlet, cashier, shift.OpenedAt, shift.ClosedAt, shift.OpeningCash, methods,
            agg?.Count ?? 0, agg?.Gross ?? 0, agg?.Disc ?? 0, agg?.Sc ?? 0, agg?.Vat ?? 0, agg?.Net ?? 0,
            voids?.Count ?? 0, voids?.Total ?? 0, -refunds, deposits, settlements, clock.UtcNow);
    }
}
