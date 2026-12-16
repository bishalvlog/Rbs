using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Shifts;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Customers;

/// <summary>Customer lookup, membership, loyalty history and credit (FR-CUS-01..03, FR-PAY-05, gap I11).</summary>
public sealed class CustomerService(IRbsDbContext db, ICurrentUser current, IClock clock, ShiftService shifts, PermissionService permissions)
{
    private IQueryable<CustomerDto> Project(IQueryable<Customer> q) => q.Select(c => new CustomerDto(
        c.CustomerId, c.FullName, c.Phone, c.Email, c.PanNo, c.Address, c.LoyaltyPoints, c.DateOfBirth,
        db.Payments.Where(p => p.CustomerId == c.CustomerId && p.Status == PaymentStatus.Success
                && ((p.Method == PaymentMethod.Credit && (p.Kind == PaymentKind.BillPayment || p.Kind == PaymentKind.Refund)) || p.Kind == PaymentKind.CreditSettlement))
            .Sum(p => p.Kind == PaymentKind.CreditSettlement ? -p.Amount : p.Amount),
        c.IsMember, c.MemberSince));

    /// <summary>Points history rows with the bill's invoice number and the staff user's name, in one query.</summary>
    private IQueryable<LoyaltyTxnDto> ProjectLoyalty(IQueryable<LoyaltyTransaction> q) => q.Select(l => new LoyaltyTxnDto(
        l.LoyaltyTransactionId, l.Type, l.BillId,
        db.Bills.IgnoreQueryFilters().Where(b => b.BillId == l.BillId).Select(b => b.InvoiceNo).FirstOrDefault(),
        l.Points, l.Reason, l.CreatedAt, l.CreatedBy,
        db.Users.IgnoreQueryFilters().Where(u => u.UserId == l.CreatedBy).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault()));

    /// <param name="membersOnly">True when staff look up a member to attach to a bill.</param>
    public async Task<PagedResult<CustomerDto>> SearchAsync(string? search, PageQuery page, CancellationToken ct, bool membersOnly = false)
    {
        var q = db.Customers.AsNoTracking();
        if (membersOnly) q = q.Where(c => c.IsMember);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(c => c.Phone.StartsWith(s) || c.FullName.Contains(s));
        }
        var total = await q.CountAsync(ct);
        var items = await Project(q.OrderBy(c => c.FullName).Skip(page.Skip).Take(page.SafeSize)).ToListAsync(ct);
        return new PagedResult<CustomerDto>(items, total, page.SafePage, page.SafeSize);
    }

    public async Task<CustomerDto> GetAsync(int id, CancellationToken ct) =>
        await Project(db.Customers.AsNoTracking().Where(c => c.CustomerId == id)).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Customer", id);

    public async Task<CustomerDto> SaveAsync(int? id, SaveCustomerRequest r, CancellationToken ct)
    {
        var phone = r.Phone.Trim();
        if (await db.Customers.IgnoreQueryFilters().AnyAsync(c => c.Phone == phone && c.CustomerId != id, ct))
            throw new ConflictException($"A customer with phone {phone} already exists.");
        var c = id is null ? db.Customers.Add(new Customer()).Entity
            : await db.Customers.FirstOrDefaultAsync(x => x.CustomerId == id, ct) ?? throw new NotFoundException("Customer", id);
        c.FullName = r.FullName.Trim();
        c.Phone = phone;
        c.Email = r.Email;
        c.PanNo = r.PanNo;
        c.Address = r.Address;
        c.DateOfBirth = r.DateOfBirth;
        await db.SaveChangesAsync(ct);
        return await GetAsync(c.CustomerId, ct);
    }

    public async Task<CustomerHistoryDto> HistoryAsync(int id, CancellationToken ct)
    {
        var customer = await GetAsync(id, ct);
        var bills = await db.Bills.AsNoTracking().Where(b => b.CustomerId == id).OrderByDescending(b => b.BillDate).Take(100)
            .Select(b => new CustomerBillDto(b.BillId, b.InvoiceNo, b.BillDate, b.GrandTotal, b.Status, b.OutletId)).ToListAsync(ct);
        var paid = db.Bills.Where(b => b.CustomerId == id && b.Status == BillStatus.Paid);
        var visits = await paid.Select(b => b.OrderId).Distinct().CountAsync(ct);
        var spent = await paid.SumAsync(b => (decimal?)b.GrandTotal, ct) ?? 0;
        var last = await paid.MaxAsync(b => (DateTime?)b.BillDate, ct);
        var loyalty = await ProjectLoyalty(db.LoyaltyTransactions.AsNoTracking().Where(l => l.CustomerId == id)
            .OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.LoyaltyTransactionId).Take(100)).ToListAsync(ct);
        return new CustomerHistoryDto(customer, visits, spent, last, bills, loyalty);
    }

    /// <summary>Every points change of a customer, newest first, page by page (the history above shows only the latest 100).</summary>
    public async Task<PagedResult<LoyaltyTxnDto>> LoyaltyHistoryAsync(int id, PageQuery page, CancellationToken ct)
    {
        if (!await db.Customers.AnyAsync(c => c.CustomerId == id, ct)) throw new NotFoundException("Customer", id);
        var q = db.LoyaltyTransactions.AsNoTracking().Where(l => l.CustomerId == id);
        var total = await q.CountAsync(ct);
        var items = await ProjectLoyalty(q.OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.LoyaltyTransactionId)
            .Skip(page.Skip).Take(page.SafeSize)).ToListAsync(ct);
        return new PagedResult<LoyaltyTxnDto>(items, total, page.SafePage, page.SafeSize);
    }

    /// <summary>The customer chooses to join the loyalty programme. Joining twice changes nothing.</summary>
    public async Task<CustomerDto> JoinMembershipAsync(int id, CancellationToken ct)
    {
        var c = await db.Customers.FirstOrDefaultAsync(x => x.CustomerId == id, ct) ?? throw new NotFoundException("Customer", id);
        if (!c.IsMember)
        {
            c.IsMember = true;
            c.MemberSince = clock.UtcNow;
            Audit.Write(db, current, clock, "JoinMembership", nameof(Customer), id, newValues: new { c.FullName, c.Phone });
            await db.SaveChangesAsync(ct);
        }
        return await GetAsync(id, ct);
    }

    /// <summary>Manual correction of a member's points (needs loyalty.adjust). The balance can never go below zero.</summary>
    public async Task<CustomerDto> AdjustPointsAsync(int id, LoyaltyAdjustmentRequest r, CancellationToken ct)
    {
        await permissions.DemandAsync(Perm.LoyaltyAdjust, ct);
        var c = await db.Customers.FirstOrDefaultAsync(x => x.CustomerId == id, ct) ?? throw new NotFoundException("Customer", id);
        if (!c.IsMember) throw new DomainException($"{c.FullName} is not a member, so has no points to adjust.");
        if (c.LoyaltyPoints + r.Points < 0) throw new DomainException($"{c.FullName} has only {c.LoyaltyPoints} points.");
        var before = c.LoyaltyPoints;
        c.LoyaltyPoints += r.Points;
        db.LoyaltyTransactions.Add(new LoyaltyTransaction
        {
            CustomerId = id, Type = LoyaltyTxnType.Adjusted, Points = r.Points, Reason = r.Reason.Trim(), CreatedAt = clock.UtcNow, CreatedBy = current.UserId,
        });
        Audit.Write(db, current, clock, "LoyaltyAdjust", nameof(Customer), id,
            oldValues: new { LoyaltyPoints = before }, newValues: new { c.LoyaltyPoints, r.Points, Reason = r.Reason.Trim() });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Customer pays off part of their credit (pay later) balance.</summary>
    public async Task<CustomerDto> SettleCreditAsync(int id, CreditSettlementRequest r, CancellationToken ct)
    {
        await permissions.DemandAsync(Perm.PaymentCreate, ct);
        var customer = await GetAsync(id, ct);
        if (r.Amount > customer.CreditOutstanding) throw new DomainException($"The outstanding credit is only Rs {customer.CreditOutstanding:N2}.");
        if (PaymentRules.NeedsReference(r.Method) && string.IsNullOrWhiteSpace(r.ReferenceNo))
            throw new DomainException("Enter the card or wallet reference number.");
        var shift = await shifts.RequireOpenShiftAsync(ct);
        db.Payments.Add(new Payment
        {
            OutletId = current.OutletId, CustomerId = id, ShiftId = shift.ShiftId, Kind = PaymentKind.CreditSettlement, Method = r.Method,
            Amount = r.Amount, ReferenceNo = r.ReferenceNo, PaidAt = clock.UtcNow, ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
        });
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }
}

public static class PaymentRules
{
    /// <summary>Card and wallet payments must carry the gateway reference (never a card number, NFR-SEC-05).</summary>
    public static bool NeedsReference(PaymentMethod m) => m is PaymentMethod.Card or PaymentMethod.ESewa or PaymentMethod.Khalti or PaymentMethod.FonepayQr;
}
