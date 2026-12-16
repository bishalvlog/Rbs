using System.Linq.Expressions;
using System.Runtime.CompilerServices;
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

/// <summary>
/// Payments (split tender, change, idempotency), settlement with stock deduction and loyalty in one transaction,
/// same-day void and refunds with credit notes (FR-PAY-01..05, FR-BIL-06..08, FR-INV-02, NFR-INT-01, gaps C3, C4, I7, I11).
/// </summary>
public sealed class PaymentService(
    IRbsDbContext db, ICurrentUser current, IClock clock, ISequenceService sequences, ShiftService shifts,
    PermissionService permissions, OutletService outlets, OrderService orders, BillingService billing,
    IRealtimeNotifier notifier, IDocumentRenderer renderer, IEmailSender email, ISmsSender sms, IBillLinkService links)
{
    public async Task<BillDto> AddPaymentAsync(int billId, AddPaymentRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 64)
            throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure("Idempotency-Key", "The Idempotency-Key header is required (max 64 characters).")]);
        var seen = await db.Payments.AsNoTracking().Where(p => p.IdempotencyKey == idempotencyKey).Select(p => new { p.BillId }).FirstOrDefaultAsync(ct);
        if (seen is not null)
        {
            if (seen.BillId != billId) throw new ConflictException("This Idempotency-Key was already used for another bill.");
            return await billing.GetAsync(billId, ct); // retry of a payment that already succeeded: return the first result
        }

        var shift = await shifts.RequireOpenShiftAsync(ct);
        var bill = await db.Bills.Include(b => b.Items).Include(b => b.Order)
            .FirstOrDefaultAsync(b => b.BillId == billId && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", billId);
        if (bill.Status is not (BillStatus.Unpaid or BillStatus.PartiallyPaid)) throw new DomainException($"The bill is {bill.Status}.");
        var amount = Money.Round2(r.Amount);
        if (amount > bill.Balance) throw new DomainException($"The amount is more than the balance of Rs {bill.Balance:N2}.");
        if (r.Method == PaymentMethod.Credit && bill.CustomerId is null) throw new DomainException("Attach a customer to pay on credit.");
        if (r.Method == PaymentMethod.Advance)
        {
            if (bill.Order!.ReservationId is null) throw new DomainException("This order has no reservation deposit.");
            var available = await orders.DepositAvailableAsync(bill.Order.ReservationId.Value, ct);
            if (amount > available) throw new DomainException($"Only Rs {available:N2} of the deposit is left.");
        }
        if (PaymentRules.NeedsReference(r.Method) && string.IsNullOrWhiteSpace(r.ReferenceNo))
            throw new DomainException("Enter the card or wallet reference number.");

        var now = clock.UtcNow;
        var payment = new Payment
        {
            OutletId = bill.OutletId, BillId = billId, ShiftId = shift.ShiftId, Kind = PaymentKind.BillPayment, Method = r.Method, Amount = amount,
            ReferenceNo = r.ReferenceNo?.Trim(), PaidAt = now, ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
            IdempotencyKey = idempotencyKey, CustomerId = r.Method == PaymentMethod.Credit ? bill.CustomerId : null,
            ReservationId = r.Method == PaymentMethod.Advance ? bill.Order!.ReservationId : null,
        };
        if (r.Method == PaymentMethod.Cash)
        {
            payment.TenderedAmount = Money.Round2(r.TenderedAmount ?? amount);
            payment.ChangeAmount = BillCalculator.Change(payment.TenderedAmount.Value, amount);
        }

        List<int> lowStock = [];
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.Payments.Add(payment);
            bill.PaidAmount += amount;
            bill.Status = bill.PaidAmount >= bill.GrandTotal ? BillStatus.Paid : BillStatus.PartiallyPaid;
            if (bill.Status == BillStatus.Paid) lowStock = await SettleAsync(bill, ct);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                // A concurrent retry with the same key won the race (it changed the bill's row version or
                // inserted the key first): return the first result.
                if (await db.Payments.AsNoTracking().AnyAsync(p => p.IdempotencyKey == idempotencyKey, CancellationToken.None))
                    return await billing.GetAsync(billId, ct);
                if (ex is DbUpdateConcurrencyException) throw new ConflictException("This bill was changed by someone else. Reload it.");
                throw;
            }
        }
        await NotifyAfterSettleAsync(bill, lowStock, ct);
        return await billing.GetAsync(billId, ct);
    }

    /// <summary>
    /// Runs when a bill becomes Paid, inside the payment transaction (NFR-INT-01): deducts recipe stock (FR-INV-02),
    /// posts loyalty points (FR-CUS-02, gap I11) and closes the order when all its bills are paid.
    /// </summary>
    private async Task<List<int>> SettleAsync(Bill bill, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var settings = await outlets.GetSettingsAsync(bill.OutletId, ct);
        var menuQty = await db.BillItems.Where(i => i.BillId == bill.BillId)
            .Select(i => new { i.OrderItem!.MenuItemId, i.Quantity }).ToListAsync(ct);
        var menuIds = menuQty.Select(m => m.MenuItemId).Distinct().ToList();
        var recipes = await db.Recipes.Where(r => menuIds.Contains(r.MenuItemId)).ToListAsync(ct);
        var usage = recipes
            .SelectMany(r => menuQty.Where(m => m.MenuItemId == r.MenuItemId).Select(m => (r.InventoryItemId, Qty: m.Quantity * r.QuantityPerServing)))
            .GroupBy(x => x.InventoryItemId).ToDictionary(g => g.Key, g => Money.Round3(g.Sum(x => x.Qty)));
        if (usage.Count > 0)
        {
            var costs = await db.InventoryItems.AsNoTracking().Where(i => usage.Keys.Contains(i.InventoryItemId))
                .ToDictionaryAsync(i => i.InventoryItemId, i => i.AverageCost, ct);
            await ApplyStockDeltasAsync(usage.Where(u => costs.ContainsKey(u.Key)).ToDictionary(u => u.Key, u => -u.Value), ct);
            foreach (var (inventoryItemId, qty) in usage.Where(u => costs.ContainsKey(u.Key)))
            {
                db.StockTransactions.Add(new StockTransaction
                {
                    InventoryItemId = inventoryItemId, TxnType = StockTxnType.Sale, Quantity = -qty, UnitCost = costs[inventoryItemId],
                    ReferenceType = nameof(Bill), ReferenceId = bill.BillId, TxnDate = now, UserId = current.UserId,
                });
            }
        }

        if (bill.CustomerId.HasValue)
        {
            var customer = await db.Customers.FirstAsync(c => c.CustomerId == bill.CustomerId, ct);
            var needed = LoyaltyRules.PointsToDeduct(bill.LoyaltyPointsRedeemed, bill.OfferPointsRedeemed);
            if (needed > 0)
            {
                if (!customer.IsMember) throw new DomainException($"{customer.FullName} is not a loyalty member.");
                if (customer.LoyaltyPoints < needed) throw new DomainException($"{customer.FullName} no longer has enough points.");
                if (bill.LoyaltyPointsRedeemed > 0)
                    AddLoyalty(customer, bill.BillId, LoyaltyTxnType.Redeemed, -bill.LoyaltyPointsRedeemed, $"Redeemed on invoice {bill.InvoiceNo}");
                if (bill.OfferPointsRedeemed > 0)
                {
                    var offer = await db.Discounts.IgnoreQueryFilters().Where(d => d.DiscountId == bill.DiscountId).Select(d => d.Name).FirstOrDefaultAsync(ct);
                    AddLoyalty(customer, bill.BillId, LoyaltyTxnType.Redeemed, -bill.OfferPointsRedeemed, $"Member offer {offer} on invoice {bill.InvoiceNo}");
                }
            }
            // only members earn; the rate is read now, so a rate change affects bills paid from then on
            var earned = customer.IsMember ? LoyaltyRules.PointsEarned(bill.GrandTotal, settings.LoyaltyPointsPer100) : 0;
            if (earned > 0)
                AddLoyalty(customer, bill.BillId, LoyaltyTxnType.Earned, earned,
                    $"Earned on invoice {bill.InvoiceNo} ({settings.LoyaltyPointsPer100:0.##} points per Rs 100)");
        }

        var otherOpen = await db.Bills.AnyAsync(b => b.OrderId == bill.OrderId && b.BillId != bill.BillId
            && (b.Status == BillStatus.Unpaid || b.Status == BillStatus.PartiallyPaid), ct);
        var order = bill.Order!;
        var unbilled = await HasUnbilledItemsAsync(order.OrderId, ct);
        if (!otherOpen && !unbilled)
        {
            order.Status = OrderStatus.Closed;
            order.Touch(now);
            if (order.TableId.HasValue)
            {
                var table = await db.Tables.FirstAsync(t => t.TableId == order.TableId, ct);
                table.Status = TableStatus.Cleaning;
                table.StatusChangedAt = now;
            }
        }
        return usage.Keys.ToList();
    }

    private async Task<bool> HasUnbilledItemsAsync(int orderId, CancellationToken ct)
    {
        var items = await db.OrderItems.Where(i => i.OrderId == orderId && i.Status != OrderItemStatus.Void)
            .Select(i => new { i.OrderItemId, i.Quantity }).ToListAsync(ct);
        var ids = items.Select(i => i.OrderItemId).ToList();
        var billed = await db.BillItems.Where(b => ids.Contains(b.OrderItemId) && b.Bill!.Status != BillStatus.Void)
            .GroupBy(b => b.OrderItemId).Select(g => new { g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        // bills being saved in this unit of work are tracked but not yet in the database
        foreach (var tracked in db.BillItems.Local.Where(b => ids.Contains(b.OrderItemId) && b.BillItemId == 0))
            billed[tracked.OrderItemId] = billed.GetValueOrDefault(tracked.OrderItemId) + tracked.Quantity;
        return items.Any(i => billed.GetValueOrDefault(i.OrderItemId) < i.Quantity);
    }

    private void AddLoyalty(Customer customer, int billId, LoyaltyTxnType type, int points, string reason)
    {
        customer.LoyaltyPoints += points;
        db.LoyaltyTransactions.Add(new LoyaltyTransaction
        {
            CustomerId = customer.CustomerId, BillId = billId, Type = type, Points = points, Reason = reason, CreatedAt = clock.UtcNow, CreatedBy = current.UserId,
        });
    }

    private async Task NotifyAfterSettleAsync(Bill bill, List<int> touchedStock, CancellationToken ct)
    {
        if (bill.Status == BillStatus.Paid)
            await notifier.TableStatusChanged(bill.OutletId, new { bill.Order!.TableId, bill.OrderId, Paid = true });
        if (touchedStock.Count == 0) return;
        var low = await db.InventoryItems.AsNoTracking()
            .Where(i => touchedStock.Contains(i.InventoryItemId) && i.CurrentStock <= i.ReorderLevel)
            .Select(i => new { i.InventoryItemId, i.Name, i.CurrentStock, i.ReorderLevel, i.Unit }).ToListAsync(ct);
        foreach (var item in low) await notifier.LowStock(bill.OutletId, item);
    }

    /// <summary>Same-day void (FR-BIL-07). The invoice keeps its number (FR-BIL-02); payments are reversed in the current shift.</summary>
    public async Task<BillDto> VoidAsync(int billId, VoidBillRequest r, CancellationToken ct)
    {
        var bill = await db.Bills.Include(b => b.Order).Include(b => b.Payments).Include(b => b.CreditNotes)
            .FirstOrDefaultAsync(b => b.BillId == billId && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", billId);
        if (bill.Status == BillStatus.Void) throw new DomainException("The bill is already void.");
        if (bill.CreditNotes.Count > 0) throw new DomainException("A refunded bill cannot be voided.");
        if (DateOnly.FromDateTime(clock.ToLocal(bill.BillDate)) != clock.Today)
            throw new DomainException("Only today's bills can be voided. Use a refund (credit note) instead.");

        var now = clock.UtcNow;
        var wasPaid = bill.Status == BillStatus.Paid;
        var paid = bill.Payments.Where(p => p.Status == PaymentStatus.Success && p.Kind == PaymentKind.BillPayment).ToList();
        Shift? shift = paid.Count > 0 ? await shifts.RequireOpenShiftAsync(ct) : null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var p in paid)
        {
            db.Payments.Add(new Payment
            {
                OutletId = bill.OutletId, BillId = billId, ShiftId = shift!.ShiftId, Kind = PaymentKind.Refund, Method = p.Method, Amount = -p.Amount,
                ReferenceNo = p.ReferenceNo, PaidAt = now, ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
                CustomerId = p.CustomerId, ReservationId = p.ReservationId,
            });
        }
        if (wasPaid) await ReverseSettlementAsync(bill, ct);
        var old = new { bill.Status, bill.GrandTotal, bill.PaidAmount };
        bill.Status = BillStatus.Void;
        bill.VoidReason = r.Reason.Trim();
        bill.VoidedByUserId = current.ApprovedByUserId ?? current.UserId;
        bill.VoidedAt = now;
        bill.PaidAmount = 0;

        var order = bill.Order!;
        order.Status = OrderStatus.Open;
        order.Touch(now);
        if (order.TableId.HasValue)
        {
            var table = await db.Tables.FirstAsync(t => t.TableId == order.TableId, ct);
            var otherOrder = await db.Orders.AnyAsync(o => o.TableId == table.TableId && o.OrderId != order.OrderId
                && (o.Status == OrderStatus.Open || o.Status == OrderStatus.Billed), ct);
            if (!otherOrder)
            {
                table.Status = TableStatus.Occupied;
                table.StatusChangedAt = now;
            }
        }
        Audit.Write(db, current, clock, "Void", nameof(Bill), billId, old, new { bill.Status, bill.VoidReason });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifier.TableStatusChanged(bill.OutletId, new { order.TableId, order.OrderId });
        return await billing.GetAsync(billId, ct);
    }

    /// <summary>
    /// Adds each delta to its item's stock in ONE atomic UPDATE (a CASE on the item id) instead of one statement per
    /// ingredient, so two cashiers never lose each other's updates. Bulk updates skip SaveChanges, so the concurrency token
    /// is renewed here, or a stale stock edit could overwrite this change.
    /// </summary>
    private async Task ApplyStockDeltasAsync(IReadOnlyDictionary<int, decimal> deltas, CancellationToken ct)
    {
        if (deltas.Count == 0) return;
        var ids = deltas.Keys.ToList();
        var item = Expression.Parameter(typeof(InventoryItem), "i");
        var itemId = Expression.Property(item, nameof(InventoryItem.InventoryItemId));
        Expression delta = Expression.Constant(0m);
        foreach (var (id, qty) in deltas)
            delta = Expression.Condition(Expression.Equal(itemId, Parameter(id)), Parameter(qty), delta);
        var newStock = Expression.Lambda<Func<InventoryItem, decimal>>(
            Expression.Add(Expression.Property(item, nameof(InventoryItem.CurrentStock)), delta), item);
        var version = Guid.NewGuid().ToByteArray();
        await db.InventoryItems.Where(i => ids.Contains(i.InventoryItemId))
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.CurrentStock, newStock).SetProperty(i => i.RowVersion, version), ct);
    }

    // a field read on a constant object is sent as a SQL parameter (like a captured variable), not inlined as a literal
    private static MemberExpression Parameter<T>(T value) =>
        Expression.Field(Expression.Constant(new StrongBox<T>(value)), nameof(StrongBox<T>.Value));

    private async Task ReverseSettlementAsync(Bill bill, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var sales = await db.StockTransactions.Where(s => s.ReferenceType == nameof(Bill) && s.ReferenceId == bill.BillId && s.TxnType == StockTxnType.Sale).ToListAsync(ct);
        // sale quantities are negative: putting them back adds -Quantity
        await ApplyStockDeltasAsync(sales.GroupBy(s => s.InventoryItemId).ToDictionary(g => g.Key, g => -g.Sum(s => s.Quantity)), ct);
        foreach (var s in sales)
        {
            db.StockTransactions.Add(new StockTransaction
            {
                InventoryItemId = s.InventoryItemId, TxnType = StockTxnType.Return, Quantity = -s.Quantity, UnitCost = s.UnitCost,
                ReferenceType = nameof(Bill), ReferenceId = bill.BillId, Reason = "Bill void", TxnDate = now, UserId = current.UserId,
            });
        }
        await ReverseLoyaltyAsync(bill, "Reversed: invoice {0} voided", ct);
    }

    private async Task ReverseLoyaltyAsync(Bill bill, string reasonFormat, CancellationToken ct)
    {
        if (bill.CustomerId is null) return;
        var net = await db.LoyaltyTransactions.Where(l => l.BillId == bill.BillId).SumAsync(l => (int?)l.Points, ct) ?? 0;
        if (net == 0) return;
        var customer = await db.Customers.FirstAsync(c => c.CustomerId == bill.CustomerId, ct);
        AddLoyalty(customer, bill.BillId, LoyaltyTxnType.Reversed, -net, string.Format(reasonFormat, bill.InvoiceNo));
    }

    /// <summary>Full or partial refund: a negative payment plus a credit note that reduces the sale and its VAT (FR-PAY-04, gap C4).</summary>
    public async Task<BillDto> RefundAsync(int billId, RefundBillRequest r, string? idempotencyKey, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey) && await db.Payments.AnyAsync(p => p.IdempotencyKey == idempotencyKey, ct))
            return await billing.GetAsync(billId, ct);
        var bill = await db.Bills.Include(b => b.Items).Include(b => b.Payments).Include(b => b.CreditNotes)
            .FirstOrDefaultAsync(b => b.BillId == billId && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", billId);
        if (bill.Status != BillStatus.Paid) throw new DomainException("Only a paid bill can be refunded.");
        var refundable = bill.GrandTotal - bill.CreditNotes.Sum(c => c.TotalAmount);
        var amount = Money.Round2(r.Amount);
        if (amount > refundable) throw new DomainException($"At most Rs {refundable:N2} can be refunded.");

        var method = r.Method ?? bill.Payments.Where(p => p.Kind == PaymentKind.BillPayment && p.Status == PaymentStatus.Success && p.Method != PaymentMethod.Advance)
            .OrderByDescending(p => p.Amount).Select(p => (PaymentMethod?)p.Method).FirstOrDefault() ?? PaymentMethod.Cash;
        if (method == PaymentMethod.Credit && bill.CustomerId is null) throw new DomainException("Credit refunds need a customer on the bill.");
        var shift = await shifts.RequireOpenShiftAsync(ct);
        var now = clock.UtcNow;
        var fy = NepaliCalendar.FiscalYear(DateOnly.FromDateTime(clock.ToLocal(now)));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var no = await sequences.NextAsync(bill.OutletId, SequenceKeys.CreditNote, fy, ct);
        // VAT and taxable value are reversed pro rata; the note that refunds the last rupee takes whatever is left,
        // so all credit notes of a bill add up exactly to the bill in the VAT register (gap C4).
        var final = amount == refundable;
        var ratio = bill.GrandTotal == 0 ? 0 : amount / bill.GrandTotal;
        var vat = final ? bill.VatAmount - bill.CreditNotes.Sum(c => c.VatAmount) : Money.Round2(bill.VatAmount * ratio);
        var taxable = final ? bill.TaxableAmount - bill.CreditNotes.Sum(c => c.TaxableAmount) : Money.Round2(bill.TaxableAmount * ratio);
        var note = new CreditNote
        {
            OutletId = bill.OutletId, BillId = billId, CreditNoteNo = "CN-" + no.ToString("D5"), FiscalYear = fy, CreditDate = now, Reason = r.Reason.Trim(),
            TaxableAmount = taxable, VatAmount = vat, TotalAmount = amount, IssuedByUserId = current.ApprovedByUserId ?? current.UserId,
        };
        var weights = bill.Items.Select(i => i.Amount - i.DiscountAmount).ToList();
        var parts = Money.Allocate(amount, weights);
        for (var i = 0; i < bill.Items.Count; i++)
            if (parts[i] != 0) note.Items.Add(new CreditNoteItem { BillItemId = bill.Items[i].BillItemId, Amount = parts[i] });
        db.CreditNotes.Add(note);
        await db.SaveChangesAsync(ct);

        db.Payments.Add(new Payment
        {
            OutletId = bill.OutletId, BillId = billId, ShiftId = shift.ShiftId, CreditNoteId = note.CreditNoteId, Kind = PaymentKind.Refund, Method = method,
            Amount = -amount, ReferenceNo = r.ReferenceNo, PaidAt = now, ReceivedByUserId = current.UserId, Status = PaymentStatus.Success,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey,
            CustomerId = method == PaymentMethod.Credit ? bill.CustomerId : null,
        });
        if (final)
        {
            bill.Status = BillStatus.Refunded;
            await ReverseLoyaltyAsync(bill, "Reversed: invoice {0} refunded", ct);
        }
        Audit.Write(db, current, clock, "Refund", nameof(Bill), billId, newValues: new { amount, note.CreditNoteNo, r.Reason, Method = method });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await billing.GetAsync(billId, ct);
    }

    // ---------- printing and sending (FR-BIL-03, 06, 08) ----------

    /// <summary>Builds the invoice for printing. The first print needs bill.print; reprints need bill.reprint or a manager PIN and say COPY.</summary>
    public async Task<InvoiceDto> PrintAsync(int billId, CancellationToken ct)
    {
        var bill = await db.Bills.FirstOrDefaultAsync(b => b.BillId == billId && b.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Bill", billId);
        if (bill.PrintCount > 0) await permissions.DemandAsync(Perm.BillReprint, ct);
        bill.PrintCount++;
        if (bill.PrintCount > 1) Audit.Write(db, current, clock, "Reprint", nameof(Bill), billId, newValues: new { bill.PrintCount });
        await db.SaveChangesAsync(ct);
        return await InvoiceAsync(billId, ct);
    }

    public async Task<InvoiceDto> InvoiceAsync(int billId, CancellationToken ct, bool scopeToOutlet = true)
    {
        var dto = await billing.GetAsync(billId, ct, anyOutlet: !scopeToOutlet);
        var bill = await db.Bills.AsNoTracking().FirstAsync(b => b.BillId == billId, ct);
        var s = await outlets.GetSettingsAsync(bill.OutletId, ct);
        var local = clock.ToLocal(dto.BillDate).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return new InvoiceDto(dto.BillId, s.Name, s.Address, s.Phone, s.PanVatNo, s.ReceiptHeader, s.ReceiptFooter, dto.InvoiceNo, dto.FiscalYear,
            local, dto.BillDateBs, dto.BuyerName, dto.BuyerPan, dto.TableNo, dto.OrderNo, dto.CashierName,
            dto.Items.Select(i => new InvoiceLineDto(i.Name, i.Quantity, i.UnitPrice, i.Amount, i.DiscountAmount)).ToList(),
            dto.SubTotal, dto.DiscountAmount, dto.ServiceCharge, s.ServiceChargeRate, dto.TaxableAmount, dto.ExemptAmount, dto.VatAmount, s.VatRate,
            dto.RoundOff, dto.GrandTotal,
            dto.Payments.Where(p => p.Kind == PaymentKind.BillPayment).Select(p => new InvoicePaymentDto(p.Method.ToString(), p.Amount, p.TenderedAmount, p.ChangeAmount)).ToList(),
            bill.PrintCount > 1, bill.PrintCount, dto.Status, s.CurrencyCode);
    }

    public async Task<RenderedFile> RenderAsync(int billId, string format, CancellationToken ct)
    {
        var invoice = await PrintAsync(billId, ct);
        return format.ToLowerInvariant() switch
        {
            "pdf" => renderer.InvoicePdf(invoice),
            "escpos" => renderer.InvoiceEscPos(invoice),
            _ => throw new DomainException("Format must be json, pdf or escpos."),
        };
    }

    public async Task EmailAsync(int billId, EmailBillRequest r, CancellationToken ct)
    {
        if (!email.IsConfigured) throw new DomainException("Email is not set up for this outlet (Smtp settings).", "email.not_configured");
        var invoice = await InvoiceAsync(billId, ct);
        var pdf = renderer.InvoicePdf(invoice);
        await email.SendAsync(r.To, $"Invoice {invoice.InvoiceNo} from {invoice.OutletName}",
            $"Thank you for dining with {invoice.OutletName}. Your invoice {invoice.InvoiceNo} for Rs {invoice.GrandTotal:N2} is attached.", pdf, ct);
        Audit.Write(db, current, clock, "EmailInvoice", nameof(Bill), billId, newValues: new { r.To });
        await db.SaveChangesAsync(ct);
    }

    public async Task SmsAsync(int billId, SmsBillRequest r, CancellationToken ct)
    {
        if (!sms.IsConfigured) throw new DomainException("SMS is not set up for this outlet (Sms settings).", "sms.not_configured");
        var invoice = await InvoiceAsync(billId, ct);
        await sms.SendAsync(r.Phone, $"{invoice.OutletName}: invoice {invoice.InvoiceNo}, Rs {invoice.GrandTotal:N2}. View: {links.CreateLink(billId)}", ct);
        Audit.Write(db, current, clock, "SmsInvoice", nameof(Bill), billId, newValues: new { r.Phone });
        await db.SaveChangesAsync(ct);
    }
}
