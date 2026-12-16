using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Billing;
using Rbs.Application.Common;
using Rbs.Application.Features.Customers;
using Rbs.Application.Features.Orders;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Shifts;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;
using Rbs.Domain.Services;

namespace Rbs.Application.Features.Bills;

/// <summary>Bill generation, split, discounts and customer details (FR-BIL-01..05, gaps C1, C2, I4..I6).</summary>
public sealed class BillingService(
    IRbsDbContext db, ICurrentUser current, IClock clock, ISequenceService sequences, ShiftService shifts,
    PermissionService permissions, OutletService outlets, OrderService orders, IRealtimeNotifier notifier)
{
    // ---------- queries ----------

    public async Task<BillDto> GetAsync(int id, CancellationToken ct, bool anyOutlet = false)
    {
        var b = await db.Bills.AsNoTracking()
            .Include(x => x.Order!).ThenInclude(o => o.Table)
            .Include(x => x.Customer).Include(x => x.Discount).Include(x => x.Cashier!).ThenInclude(u => u.Staff)
            .Include(x => x.Items).ThenInclude(i => i.OrderItem!).ThenInclude(oi => oi.MenuItem)
            .Include(x => x.Taxes).ThenInclude(t => t.Tax)
            .Include(x => x.Payments)
            .Include(x => x.CreditNotes)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.BillId == id && (anyOutlet || x.OutletId == current.OutletId), ct) ?? throw new NotFoundException("Bill", id);
        var settings = await outlets.GetSettingsAsync(b.OutletId, ct);
        var userIds = b.Payments.Select(p => p.ReceivedByUserId).Concat(b.CreditNotes.Select(c => c.IssuedByUserId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.UserId))
            .Select(u => new { u.UserId, Name = u.Staff != null ? u.Staff.FullName : u.Username }).ToDictionaryAsync(u => u.UserId, u => u.Name, ct);
        var discountIds = b.Items.Where(i => i.DiscountId.HasValue).Select(i => i.DiscountId!.Value).Distinct().ToList();
        var discountNames = await db.Discounts.AsNoTracking().IgnoreQueryFilters().Where(d => discountIds.Contains(d.DiscountId))
            .ToDictionaryAsync(d => d.DiscountId, d => d.Name, ct);
        var deposit = b.Order!.ReservationId is null ? 0 : await orders.DepositAvailableAsync(b.Order.ReservationId.Value, ct);
        var refunded = b.CreditNotes.Sum(c => c.TotalAmount);
        var local = clock.ToLocal(b.BillDate);

        return new BillDto(b.BillId, b.InvoiceNo, b.FiscalYear, b.BillDate, NepaliCalendar.ToBs(DateOnly.FromDateTime(local)).ToString(),
            b.OrderId, b.Order.OrderNo, b.Order.OrderType, b.Order.Table?.TableNo, b.CustomerId, b.Customer?.FullName, b.Customer?.LoyaltyPoints ?? 0,
            b.BuyerName, b.BuyerPan, b.Cashier!.DisplayName, b.SubTotal, b.Items.Sum(i => i.DiscountAmount), b.BillDiscountAmount, b.DiscountAmount,
            b.Discount?.Name, b.LoyaltyPointsRedeemed, b.ServiceCharge, b.TaxableAmount, b.ExemptAmount, b.VatAmount, b.RoundOff, b.GrandTotal,
            b.PaidAmount, b.Balance, b.Status, b.PrintCount, b.VoidReason, deposit,
            b.Status is BillStatus.Paid or BillStatus.Refunded ? b.GrandTotal - refunded : 0,
            b.Status != BillStatus.Void && b.CreditNotes.Count == 0 && DateOnly.FromDateTime(local) == clock.Today,
            settings.ServiceChargeRate, settings.VatRate,
            b.Items.OrderBy(i => i.BillItemId).Select(i => new BillItemDto(i.BillItemId, i.OrderItemId, i.OrderItem!.MenuItem!.Name, i.Quantity,
                i.UnitPrice, i.Amount, i.DiscountAmount, i.DiscountId.HasValue ? discountNames.GetValueOrDefault(i.DiscountId.Value) : null,
                i.IsServiceChargeable, i.TaxId)).ToList(),
            b.Taxes.Select(t => new BillTaxDto(t.TaxId, t.Tax!.Name, t.TaxableAmount, t.TaxAmount)).ToList(),
            b.Payments.OrderBy(p => p.PaymentId).Select(p => new PaymentDto(p.PaymentId, p.Kind, p.Method, p.Amount, p.TenderedAmount, p.ChangeAmount,
                p.ReferenceNo, p.PaidAt, names.GetValueOrDefault(p.ReceivedByUserId, ""), p.Status)).ToList(),
            b.CreditNotes.OrderBy(c => c.CreditNoteId).Select(c => new CreditNoteDto(c.CreditNoteId, c.CreditNoteNo, c.FiscalYear, c.CreditDate,
                c.Reason, c.TaxableAmount, c.VatAmount, c.TotalAmount, names.GetValueOrDefault(c.IssuedByUserId, ""))).ToList(),
            Convert.ToBase64String(b.RowVersion), b.OfferPointsRedeemed, b.Customer?.IsMember ?? false);
    }

    public async Task<PagedResult<BillSummaryDto>> ListAsync(DateOnly? from, DateOnly? to, BillStatus? status, int? cashierId, string? search,
        PageQuery page, CancellationToken ct)
    {
        var q = db.Bills.AsNoTracking().Where(b => b.OutletId == current.OutletId);
        if (from.HasValue) q = q.Where(b => b.BillDate >= clock.ToUtc(from.Value.ToDateTime(TimeOnly.MinValue)));
        if (to.HasValue) q = q.Where(b => b.BillDate < clock.ToUtc(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        if (status.HasValue) q = q.Where(b => b.Status == status);
        if (cashierId.HasValue) q = q.Where(b => b.CashierUserId == cashierId);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(b => b.InvoiceNo.Contains(search.Trim()) || b.Customer!.FullName.Contains(search.Trim()));
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(b => b.BillDate).Skip(page.Skip).Take(page.SafeSize)
            .Select(b => new BillSummaryDto(b.BillId, b.InvoiceNo, b.FiscalYear, b.BillDate, b.Order!.OrderNo,
                b.Order.Table != null ? b.Order.Table.TableNo : null, b.Customer != null ? b.Customer.FullName : b.BuyerName,
                b.Cashier!.Staff != null ? b.Cashier.Staff.FullName : b.Cashier.Username, b.GrandTotal, b.PaidAmount, b.DiscountAmount,
                b.Status, b.PrintCount, b.CreditNotes.Sum(c => (decimal?)c.TotalAmount) ?? 0))
            .ToListAsync(ct);
        return new PagedResult<BillSummaryDto>(items, total, page.SafePage, page.SafeSize);
    }

    // ---------- generate and split ----------

    /// <summary>
    /// Generates one bill, an equal split (2-10) or an item split from the order's unbilled lines. Each bill gets the next gap-free
    /// invoice number for its outlet and fiscal year, inside the same transaction (gaps C1, C2).
    /// </summary>
    public async Task<IReadOnlyList<BillDto>> GenerateAsync(int orderId, GenerateBillRequest r, CancellationToken ct)
    {
        var order = await db.Orders.Include(o => o.Customer)
            .FirstOrDefaultAsync(o => o.OrderId == orderId && o.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Order", orderId);
        if (!string.IsNullOrEmpty(r.RowVersion)) db.SetOriginalRowVersion(order, Convert.FromBase64String(r.RowVersion));
        if (order.Status != OrderStatus.Open) throw new DomainException("Only an open order can be billed.");

        var items = await db.OrderItems.Include(i => i.MenuItem!).ThenInclude(m => m.Tax)
            .Where(i => i.OrderId == orderId && i.Status != OrderItemStatus.Void).ToListAsync(ct);
        if (items.Any(i => i.Status == OrderItemStatus.Pending)) throw new DomainException("Send or remove the unsent items first.");
        var itemIds = items.Select(i => i.OrderItemId).ToList();
        var billedQty = await db.BillItems.Where(b => itemIds.Contains(b.OrderItemId) && b.Bill!.Status != BillStatus.Void)
            .GroupBy(b => b.OrderItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var billable = items.Select(i => (Item: i, Qty: i.Quantity - billedQty.GetValueOrDefault(i.OrderItemId))).Where(x => x.Qty > 0).ToList();
        if (billable.Count == 0) throw new DomainException("There is nothing left to bill on this order.");

        var settings = await outlets.GetSettingsAsync(order.OutletId, ct);
        var groups = BuildGroups(r, billable, settings.VatRate);

        var shift = await db.Shifts.FirstOrDefaultAsync(s => s.UserId == current.UserId && s.OutletId == current.OutletId && s.Status == ShiftStatus.Open, ct)
                    ?? await shifts.RequireOutletShiftAsync(ct);
        var now = clock.UtcNow;
        var fy = NepaliCalendar.FiscalYear(DateOnly.FromDateTime(clock.ToLocal(now)));
        var bills = new List<Bill>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // one round trip for all invoice numbers of a split, not one per bill
        var no = await sequences.NextBlockAsync(order.OutletId, SequenceKeys.Invoice, fy, groups.Count, ct) - 1;
        foreach (var lines in groups)
        {
            no++;
            var bill = new Bill
            {
                OutletId = order.OutletId, OrderId = orderId, ShiftId = shift.ShiftId, CustomerId = order.CustomerId, CashierUserId = current.UserId,
                InvoiceNo = no.ToString("D5"), FiscalYear = fy, BillDate = now, Status = BillStatus.Unpaid,
                BuyerName = order.Customer?.FullName, BuyerPan = order.Customer?.PanNo, Items = lines,
            };
            Recalculate(bill, settings);
            db.Bills.Add(bill);
            bills.Add(bill);
        }
        order.Status = OrderStatus.Billed;
        order.Touch(now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This order was changed by someone else.");
        }
        await tx.CommitAsync(ct);
        await notifier.TableStatusChanged(current.OutletId, new { order.TableId, order.OrderId, Billed = true });
        var result = new List<BillDto>();
        foreach (var b in bills) result.Add(await GetAsync(b.BillId, ct));
        return result;
    }

    private static BillItem NewLine(OrderItem i, decimal qty, decimal amount, decimal vatRate)
    {
        var unit = i.UnitPrice;
        if (i.MenuItem!.Tax is { IsInclusive: true })
        {
            unit = BillCalculator.ExcludeVat(unit, vatRate);
            amount = BillCalculator.ExcludeVat(amount, vatRate);
        }
        return new BillItem
        {
            OrderItemId = i.OrderItemId, Quantity = qty, UnitPrice = unit, Amount = amount,
            IsServiceChargeable = i.MenuItem.IsServiceChargeable, TaxId = i.MenuItem.TaxId,
        };
    }

    /// <summary>Builds the bill lines for each bill. Equal splits divide item amounts with the leftover paisa on the last bill (gap I6).</summary>
    internal static List<List<BillItem>> BuildGroups(GenerateBillRequest r, IReadOnlyList<(OrderItem Item, decimal Qty)> billable, decimal vatRate)
    {
        decimal LineAmount(OrderItem i, decimal qty) => qty == i.Quantity ? i.LineTotal : Money.Round2(qty * i.UnitPrice);
        switch (r.Mode)
        {
            case SplitMode.Single:
                return [billable.Select(b => NewLine(b.Item, b.Qty, LineAmount(b.Item, b.Qty), vatRate)).ToList()];
            case SplitMode.Equal:
            {
                var ways = r.Ways ?? 2;
                var groups = Enumerable.Range(0, ways).Select(_ => new List<BillItem>()).ToList();
                foreach (var (item, qty) in billable)
                {
                    var amounts = Money.SplitEqually(LineAmount(item, qty), ways);
                    var qtys = Money.SplitEqually(qty, ways);
                    for (var w = 0; w < ways; w++) groups[w].Add(NewLine(item, qtys[w], amounts[w], vatRate));
                }
                return groups;
            }
            case SplitMode.ByItem:
            {
                var requested = r.Groups!.SelectMany(g => g).GroupBy(l => l.OrderItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
                foreach (var (item, qty) in billable)
                    if (requested.GetValueOrDefault(item.OrderItemId) != qty)
                        throw new DomainException($"Put all {qty:0.##} of {item.MenuItem!.Name} into the bills.");
                if (requested.Keys.Any(id => billable.All(b => b.Item.OrderItemId != id)))
                    throw new DomainException("A split line refers to an item that is not on this order or is already billed.");

                var remaining = billable.ToDictionary(b => b.Item.OrderItemId, b => (b.Item, Qty: b.Qty, Amount: LineAmount(b.Item, b.Qty)));
                var groups = new List<List<BillItem>>();
                foreach (var g in r.Groups!)
                {
                    var lines = new List<BillItem>();
                    foreach (var l in g.GroupBy(x => x.OrderItemId).Select(x => new SplitLine(x.Key, x.Sum(y => y.Quantity))))
                    {
                        var rem = remaining[l.OrderItemId];
                        var amount = l.Quantity == rem.Qty ? rem.Amount : Money.Round2(l.Quantity * rem.Item.UnitPrice);
                        remaining[l.OrderItemId] = (rem.Item, rem.Qty - l.Quantity, rem.Amount - amount);
                        lines.Add(NewLine(rem.Item, l.Quantity, amount, vatRate));
                    }
                    groups.Add(lines);
                }
                return groups;
            }
            default:
                throw new DomainException("Unknown split mode.");
        }
    }

    /// <summary>Applies BillCalculator to a bill and copies the results (FR-BIL-01).</summary>
    internal static void Recalculate(Bill bill, OutletSettingsDto settings)
    {
        var totals = BillCalculator.Calculate(
            bill.Items.Select(i => new BillLine(i.Amount, i.DiscountAmount, i.IsServiceChargeable, i.TaxId)).ToList(),
            bill.BillDiscountAmount, new BillRates(settings.ServiceChargeRate, settings.VatRate));
        bill.SubTotal = totals.SubTotal;
        bill.BillDiscountAmount = totals.BillDiscount;
        bill.DiscountAmount = totals.DiscountAmount;
        bill.ServiceCharge = totals.ServiceCharge;
        bill.TaxableAmount = totals.TaxableAmount;
        bill.ExemptAmount = totals.ExemptAmount;
        bill.VatAmount = totals.VatAmount;
        bill.RoundOff = totals.RoundOff;
        bill.GrandTotal = totals.GrandTotal;
        bill.Taxes.Clear();
        foreach (var t in totals.Taxes.Where(t => t.TaxId.HasValue))
            bill.Taxes.Add(new BillTax { TaxId = t.TaxId!.Value, TaxableAmount = t.TaxableAmount, TaxAmount = t.TaxAmount });
    }

    // ---------- discount ----------

    /// <summary>Applies a percentage or flat discount to the bill or to chosen items (FR-BIL-05, gap I5). Over the limit needs discount.approve.</summary>
    public async Task<BillDto> ApplyDiscountAsync(int id, ApplyDiscountRequest r, CancellationToken ct)
    {
        var bill = await LoadEditableAsync(id, r.RowVersion, ct);
        var settings = await outlets.GetSettingsAsync(bill.OutletId, ct);
        var now = clock.UtcNow;

        Discount? scheme = null;
        if (r.DiscountId.HasValue || !string.IsNullOrWhiteSpace(r.CouponCode))
        {
            var code = r.CouponCode?.Trim().ToUpperInvariant();
            scheme = await db.Discounts.Include(d => d.MenuItems).Include(d => d.Categories).FirstOrDefaultAsync(d =>
                         (r.DiscountId.HasValue ? d.DiscountId == r.DiscountId : d.Code == code) && (d.OutletId == null || d.OutletId == bill.OutletId), ct)
                     ?? throw new DomainException(r.DiscountId.HasValue ? "Discount scheme not found." : "Coupon code not recognised.");
            if (!scheme.IsActive || scheme.ValidFrom > now || (scheme.ValidTo.HasValue && scheme.ValidTo < now))
                throw new DomainException($"{scheme.Name} is not valid now.");
            if (bill.SubTotal < scheme.MinBillAmount) throw new DomainException($"{scheme.Name} needs a bill of at least Rs {scheme.MinBillAmount:N2}.");
            if (scheme.PointsCost > 0 && r.Scope == DiscountScope.Items) throw new DomainException($"{scheme.Name} is a member offer and applies to the whole bill.");
        }
        var type = scheme?.DiscountType ?? r.DiscountType;
        var value = scheme?.Value ?? r.Value ?? 0;
        var isPct = type == DiscountType.Percentage;

        if (r.Scope == DiscountScope.Items || scheme?.AppliesTo == DiscountAppliesTo.Items)
        {
            HashSet<int> ids;
            if (scheme?.AppliesTo == DiscountAppliesTo.Items)
            {
                // an item scheme picks its own lines; lines the cashier names must be among them
                var eligible = await EligibleLinesAsync(bill, scheme, ct);
                if (eligible.Count == 0) throw new DomainException($"No item on this bill is covered by {scheme.Name}.");
                ids = r.BillItemIds is { Count: > 0 } ? r.BillItemIds.ToHashSet() : eligible;
                if (ids.Any(x => !eligible.Contains(x))) throw new DomainException($"{scheme.Name} does not cover every chosen item.");
                if (r.RedeemPoints > 0) throw new DomainException("Points are redeemed on the whole bill.");
            }
            else ids = (r.BillItemIds is { Count: > 0 } ? r.BillItemIds : throw new DomainException("Choose the items to discount.")).ToHashSet();
            if (ids.Any(x => bill.Items.All(i => i.BillItemId != x))) throw new DomainException("An item is not on this bill.");
            foreach (var item in bill.Items.Where(i => ids.Contains(i.BillItemId)))
            {
                item.DiscountAmount = value == 0 ? 0 : BillCalculator.DiscountValue(isPct, value, item.Amount, scheme?.MaxDiscountAmount);
                item.DiscountId = value == 0 ? null : scheme?.DiscountId;
            }
        }
        else
        {
            var afterItems = bill.Items.Sum(i => i.Amount - i.DiscountAmount);
            var amount = value == 0 || type is null ? 0 : BillCalculator.DiscountValue(isPct, value, afterItems, scheme?.MaxDiscountAmount);
            // a member offer costs its points only when it actually takes money off
            var offerPoints = amount > 0 && scheme is { PointsCost: > 0 } ? scheme.PointsCost : 0;
            var pointsNeeded = LoyaltyRules.PointsToDeduct(r.RedeemPoints, offerPoints);
            var loyaltyAmount = 0m;
            if (pointsNeeded > 0)
            {
                var customer = bill.CustomerId is null ? null : await db.Customers.FirstOrDefaultAsync(c => c.CustomerId == bill.CustomerId, ct);
                if (customer is null) throw new DomainException("Attach a member to use loyalty points.");
                if (!customer.IsMember) throw new DomainException($"{customer.FullName} is not a loyalty member.");
                if (customer.LoyaltyPoints < pointsNeeded) throw new DomainException($"{customer.FullName} has only {customer.LoyaltyPoints} points; this needs {pointsNeeded}.");
                loyaltyAmount = LoyaltyRules.RedemptionValue(r.RedeemPoints, settings.LoyaltyPointValue);
            }
            bill.BillDiscountAmount = Math.Min(afterItems, amount + loyaltyAmount);
            bill.LoyaltyPointsRedeemed = r.RedeemPoints;
            bill.OfferPointsRedeemed = offerPoints;
            bill.DiscountId = amount > 0 ? scheme?.DiscountId : null;
        }

        Recalculate(bill, settings);
        var pct = bill.SubTotal == 0 ? 0 : bill.DiscountAmount / bill.SubTotal * 100;
        if (scheme?.RequiresApproval == true || pct > settings.DiscountApprovalLimitPct)
            await permissions.DemandAsync(Perm.DiscountApprove, ct);
        Audit.Write(db, current, clock, "Discount", nameof(Bill), id, newValues: new { bill.DiscountAmount, Percent = Math.Round(pct, 2), scheme?.Name });
        await SaveAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<BillDto> SetCustomerAsync(int id, SetBillCustomerRequest r, CancellationToken ct)
    {
        var bill = await db.Bills.Include(b => b.Order).FirstOrDefaultAsync(b => b.BillId == id && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", id);
        if (bill.Status is not (BillStatus.Unpaid or BillStatus.PartiallyPaid)) throw new DomainException("A paid bill cannot be edited.");
        if (bill.LoyaltyPointsRedeemed + bill.OfferPointsRedeemed > 0 && r.CustomerId != bill.CustomerId)
            throw new DomainException("Remove the redeemed points or member offer before changing the customer.");
        Customer? customer = null;
        if (r.CustomerId.HasValue)
            customer = await db.Customers.FirstOrDefaultAsync(c => c.CustomerId == r.CustomerId, ct) ?? throw new DomainException("Customer not found.");
        bill.CustomerId = r.CustomerId;
        bill.BuyerName = string.IsNullOrWhiteSpace(r.BuyerName) ? customer?.FullName : r.BuyerName.Trim();
        bill.BuyerPan = string.IsNullOrWhiteSpace(r.BuyerPan) ? customer?.PanNo : r.BuyerPan.Trim();
        if (bill.Order!.CustomerId is null && r.CustomerId.HasValue) bill.Order.CustomerId = r.CustomerId;
        await SaveAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Bill lines whose menu item, its category or that category's parent is a target of the item discount.</summary>
    private async Task<HashSet<int>> EligibleLinesAsync(Bill bill, Discount scheme, CancellationToken ct)
    {
        var items = scheme.MenuItems.Select(x => x.MenuItemId).ToList();
        var categories = scheme.Categories.Select(x => x.CategoryId).ToList();
        var billItemIds = bill.Items.Select(i => i.BillItemId).ToList();
        return (await db.BillItems.AsNoTracking()
                .Where(b => billItemIds.Contains(b.BillItemId))
                .Where(b => items.Contains(b.OrderItem!.MenuItemId)
                            || categories.Contains(b.OrderItem!.MenuItem!.CategoryId)
                            || (b.OrderItem!.MenuItem!.Category!.ParentCategoryId != null
                                && categories.Contains(b.OrderItem.MenuItem.Category.ParentCategoryId.Value)))
                .Select(b => b.BillItemId).ToListAsync(ct))
            .ToHashSet();
    }

    private async Task<Bill> LoadEditableAsync(int id, string? rowVersion, CancellationToken ct)
    {
        var bill = await db.Bills.Include(b => b.Items).Include(b => b.Taxes)
            .FirstOrDefaultAsync(b => b.BillId == id && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", id);
        if (!string.IsNullOrEmpty(rowVersion)) db.SetOriginalRowVersion(bill, Convert.FromBase64String(rowVersion));
        if (bill.Status != BillStatus.Unpaid || bill.PaidAmount != 0)
            throw new DomainException("Discounts must be applied before any payment. A paid bill cannot be edited.");
        return bill;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This bill was changed by someone else."); }
    }
}
