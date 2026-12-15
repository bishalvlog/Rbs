using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Enums;
using Rbs.Domain.Services;

namespace Rbs.Application.Features.Reports;

/// <summary>Dashboard and reports (FR-RPT-01..05). Aggregation runs in SQL; every report filters by date range and outlet.</summary>
public sealed class ReportService(IRbsDbContext db, ICurrentUser current, IClock clock)
{
    private (DateTime FromUtc, DateTime ToUtc, string Label) Range(ReportQuery q)
    {
        if (!string.IsNullOrWhiteSpace(q.Month))
        {
            var parts = q.Month.Split('-');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var y) || !int.TryParse(parts[1], out var m) || m is < 1 or > 12)
                throw new DomainException("Month must be a Bikram Sambat month such as 2083-08.");
            var (from, to) = NepaliCalendar.MonthRange(y, m);
            return (clock.ToUtc(from.ToDateTime(TimeOnly.MinValue)), clock.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)),
                $"{NepaliCalendar.MonthNames[m - 1]} {y} ({from:yyyy-MM-dd} to {to:yyyy-MM-dd})");
        }
        var f = q.From ?? clock.Today;
        var t = q.To ?? f;
        if (t < f) throw new DomainException("The end date is before the start date.");
        if (t.DayNumber - f.DayNumber > 366) throw new DomainException("Choose a range of one year or less.");
        return (clock.ToUtc(f.ToDateTime(TimeOnly.MinValue)), clock.ToUtc(t.AddDays(1).ToDateTime(TimeOnly.MinValue)), $"{f:yyyy-MM-dd} to {t:yyyy-MM-dd}");
    }

    public async Task<ReportResult> RunAsync(string key, ReportQuery q, CancellationToken ct)
    {
        if (!ReportKeys.Titles.TryGetValue(key, out var title)) throw new NotFoundException("Report", key);
        var (from, to, label) = Range(q);
        var outlet = await db.Outlets.AsNoTracking().Where(o => o.OutletId == current.OutletId).Select(o => o.Name).FirstAsync(ct);
        var (cols, rows, totals, chart) = key switch
        {
            ReportKeys.DailySales => await DailySalesAsync(from, to, ct),
            ReportKeys.ItemSales => await ItemSalesAsync(from, to, byCategory: false, ct),
            ReportKeys.CategorySales => await ItemSalesAsync(from, to, byCategory: true, ct),
            ReportKeys.PaymentMethods => await PaymentMethodsAsync(from, to, ct),
            ReportKeys.DiscountsVoids => await DiscountsVoidsAsync(from, to, ct),
            ReportKeys.WaiterPerformance => await WaiterPerformanceAsync(from, to, ct),
            ReportKeys.SalesVatRegister => await SalesRegisterAsync(from, to, ct),
            ReportKeys.PurchaseVatRegister => await PurchaseRegisterAsync(from, to, ct),
            ReportKeys.StockCurrent => await StockCurrentAsync(ct),
            ReportKeys.StockMovement => await StockMovementAsync(from, to, ct),
            ReportKeys.Wastage => await WastageAsync(from, to, ct),
            ReportKeys.ConsumptionVsSales => await ConsumptionAsync(from, to, ct),
            _ => throw new NotFoundException("Report", key),
        };
        return new ReportResult(key, title, outlet, key == ReportKeys.StockCurrent ? $"As of {clock.ToLocal(clock.UtcNow):yyyy-MM-dd HH:mm}" : label,
            cols, rows, totals, chart.Label, chart.Value);
    }

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    private static Dictionary<string, object?> Totals(IReadOnlyList<Dictionary<string, object?>> rows, string labelKey, params string[] keys)
    {
        var t = new Dictionary<string, object?> { [labelKey] = "Total" };
        foreach (var k in keys) t[k] = rows.Sum(r => r[k] is decimal d ? d : r[k] is int i ? i : 0m);
        return t;
    }

    private IQueryable<Domain.Entities.Bill> Bills(DateTime from, DateTime to) =>
        db.Bills.AsNoTracking().Where(b => b.OutletId == current.OutletId && b.BillDate >= from && b.BillDate < to);

    private async Task<ReportData> DailySalesAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var bills = await Bills(from, to).Where(b => b.Status != BillStatus.Void)
            .Select(b => new { b.BillDate, b.SubTotal, b.DiscountAmount, b.ServiceCharge, b.VatAmount, b.GrandTotal }).ToListAsync(ct);
        var notes = await db.CreditNotes.AsNoTracking().Where(c => c.OutletId == current.OutletId && c.CreditDate >= from && c.CreditDate < to)
            .Select(c => new { c.CreditDate, c.TotalAmount }).ToListAsync(ct);
        var days = bills.Select(b => DateOnly.FromDateTime(clock.ToLocal(b.BillDate))).Union(notes.Select(n => DateOnly.FromDateTime(clock.ToLocal(n.CreditDate))))
            .Distinct().OrderBy(d => d);
        var rows = days.Select(d =>
        {
            var day = bills.Where(b => DateOnly.FromDateTime(clock.ToLocal(b.BillDate)) == d).ToList();
            var cn = notes.Where(n => DateOnly.FromDateTime(clock.ToLocal(n.CreditDate)) == d).Sum(n => n.TotalAmount);
            var gross = day.Sum(b => b.GrandTotal);
            return Row(("date", d.ToString("yyyy-MM-dd")), ("dateBs", NepaliCalendar.ToBs(d).ToString()), ("bills", day.Count),
                ("subTotal", day.Sum(b => b.SubTotal)), ("discount", day.Sum(b => b.DiscountAmount)), ("serviceCharge", day.Sum(b => b.ServiceCharge)),
                ("vat", day.Sum(b => b.VatAmount)), ("grandTotal", gross), ("creditNotes", cn), ("netSales", gross - cn),
                ("averageBill", day.Count == 0 ? 0m : Money.Round2(gross / day.Count)));
        }).ToList();
        return new([new("date", "Date (AD)", "date"), new("dateBs", "Date (BS)"), new("bills", "Bills", "number"), new("subTotal", "Subtotal", "money"),
                new("discount", "Discount", "money"), new("serviceCharge", "Service charge", "money"), new("vat", "VAT", "money"),
                new("grandTotal", "Grand total", "money"), new("creditNotes", "Credit notes", "money"), new("netSales", "Net sales", "money"),
                new("averageBill", "Average bill", "money")],
            rows, Totals(rows, "date", "bills", "subTotal", "discount", "serviceCharge", "vat", "grandTotal", "creditNotes", "netSales"), ("date", "netSales"));
    }

    private async Task<ReportData> ItemSalesAsync(DateTime from, DateTime to, bool byCategory, CancellationToken ct)
    {
        // net per line = amount - item discount - its pro-rata share of the bill-level discount
        var lines = await db.BillItems.AsNoTracking()
            .Where(i => i.Bill!.OutletId == current.OutletId && i.Bill.BillDate >= from && i.Bill.BillDate < to && i.Bill.Status != BillStatus.Void)
            .Select(i => new
            {
                Item = i.OrderItem!.MenuItem!.Name, Code = i.OrderItem.MenuItem.Code, Category = i.OrderItem.MenuItem.Category!.Name,
                i.Quantity, i.Amount, i.DiscountAmount, i.Bill.BillDiscountAmount,
                BillBase = i.Bill.SubTotal - (i.Bill.DiscountAmount - i.Bill.BillDiscountAmount),
            }).ToListAsync(ct);
        var enriched = lines.Select(l =>
        {
            var net = l.Amount - l.DiscountAmount;
            var share = l.BillBase == 0 ? 0 : Money.Round2(l.BillDiscountAmount * net / l.BillBase);
            return new { Key = byCategory ? l.Category : $"{l.Code}|{l.Item}|{l.Category}", l.Quantity, l.Amount, Discount = l.DiscountAmount + share };
        });
        var rows = enriched.GroupBy(x => x.Key).Select(g =>
        {
            var gross = g.Sum(x => x.Amount);
            var disc = g.Sum(x => x.Discount);
            if (byCategory)
                return Row(("category", g.Key), ("quantity", g.Sum(x => x.Quantity)), ("gross", gross), ("discount", disc), ("net", gross - disc));
            var parts = g.Key.Split('|');
            return Row(("code", parts[0]), ("item", parts[1]), ("category", parts[2]), ("quantity", g.Sum(x => x.Quantity)), ("gross", gross),
                ("discount", disc), ("net", gross - disc));
        }).OrderByDescending(r => (decimal)r["net"]!).ToList();
        if (byCategory)
            return new([new("category", "Category"), new("quantity", "Qty", "number"), new("gross", "Gross", "money"), new("discount", "Discount", "money"),
                new("net", "Net sales", "money")], rows, Totals(rows, "category", "quantity", "gross", "discount", "net"), ("category", "net"));
        return new([new("code", "Code"), new("item", "Item"), new("category", "Category"), new("quantity", "Qty", "number"), new("gross", "Gross", "money"),
            new("discount", "Discount", "money"), new("net", "Net sales", "money")], rows, Totals(rows, "code", "quantity", "gross", "discount", "net"), ("item", "net"));
    }

    private async Task<ReportData> PaymentMethodsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var data = await db.Payments.AsNoTracking()
            .Where(p => p.OutletId == current.OutletId && p.PaidAt >= from && p.PaidAt < to && p.Status == PaymentStatus.Success)
            .GroupBy(p => new { p.Method, p.Kind })
            .Select(g => new { g.Key.Method, g.Key.Kind, Count = g.Count(), Amount = g.Sum(p => p.Amount) }).ToListAsync(ct);
        var rows = data.GroupBy(d => d.Method).OrderBy(g => g.Key).Select(g => Row(
            ("method", g.Key.ToString()),
            ("count", g.Where(x => x.Kind == PaymentKind.BillPayment).Sum(x => x.Count)),
            ("payments", g.Where(x => x.Kind == PaymentKind.BillPayment).Sum(x => x.Amount)),
            ("deposits", g.Where(x => x.Kind == PaymentKind.Deposit).Sum(x => x.Amount)),
            ("settlements", g.Where(x => x.Kind == PaymentKind.CreditSettlement).Sum(x => x.Amount)),
            ("refunds", g.Where(x => x.Kind == PaymentKind.Refund).Sum(x => x.Amount)),
            ("net", g.Sum(x => x.Amount)))).ToList();
        return new([new("method", "Method"), new("count", "Payments", "number"), new("payments", "Bill payments", "money"), new("deposits", "Deposits", "money"),
                new("settlements", "Credit settled", "money"), new("refunds", "Refunds", "money"), new("net", "Net", "money")],
            rows, Totals(rows, "method", "count", "payments", "deposits", "settlements", "refunds", "net"), ("method", "net"));
    }

    private async Task<ReportData> DiscountsVoidsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var bills = await Bills(from, to).Where(b => b.DiscountAmount > 0 || b.Status == BillStatus.Void)
            .Select(b => new
            {
                b.BillDate, b.InvoiceNo, b.Status, b.DiscountAmount, b.GrandTotal, b.SubTotal, b.VoidReason,
                Scheme = b.Discount != null ? b.Discount.Name : null,
                Cashier = b.Cashier!.Staff != null ? b.Cashier.Staff.FullName : b.Cashier.Username,
                VoidedBy = db.Users.Where(u => u.UserId == b.VoidedByUserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(),
            }).ToListAsync(ct);
        var items = await db.OrderItems.AsNoTracking()
            .Where(i => i.Order!.OutletId == current.OutletId && i.Status == OrderItemStatus.Void && i.KotId != null && i.UpdatedAt >= from && i.UpdatedAt < to)
            .Select(i => new
            {
                Date = i.UpdatedAt!.Value, i.Order!.OrderNo, i.MenuItem!.Name, i.LineTotal, i.VoidReason,
                By = db.Users.Where(u => u.UserId == i.VoidedByUserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(),
            }).ToListAsync(ct);
        var rows = bills.Select(b => Row(("date", clock.ToLocal(b.BillDate).ToString("yyyy-MM-dd HH:mm")),
                ("type", b.Status == BillStatus.Void ? "Bill void" : "Discount"), ("reference", "Invoice " + b.InvoiceNo),
                ("detail", b.Status == BillStatus.Void ? b.VoidReason : (b.Scheme ?? "Manual") + $" ({(b.SubTotal == 0 ? 0 : Math.Round(b.DiscountAmount / b.SubTotal * 100, 1))}%)"),
                ("amount", b.Status == BillStatus.Void ? b.GrandTotal : b.DiscountAmount), ("user", b.Cashier), ("approvedBy", b.VoidedBy)))
            .Concat(items.Select(i => Row(("date", clock.ToLocal(i.Date).ToString("yyyy-MM-dd HH:mm")), ("type", "Item void"),
                ("reference", "Order " + i.OrderNo), ("detail", $"{i.Name}: {i.VoidReason}"), ("amount", i.LineTotal), ("user", i.By), ("approvedBy", i.By))))
            .OrderBy(r => (string)r["date"]!).ToList();
        return new([new("date", "Date"), new("type", "Type"), new("reference", "Reference"), new("detail", "Detail"), new("amount", "Amount", "money"),
            new("user", "Cashier / voided by"), new("approvedBy", "Approved by")], rows, Totals(rows, "date", "amount"), ("type", "amount"));
    }

    private async Task<ReportData> WaiterPerformanceAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var raw = await Bills(from, to).Where(b => b.Status != BillStatus.Void)
            .Select(b => new { Waiter = b.Order!.Waiter != null ? b.Order.Waiter.FullName : "Unassigned", b.OrderId, b.Order.GuestCount, b.GrandTotal })
            .ToListAsync(ct);
        var data = raw.GroupBy(b => b.Waiter).Select(g => new
        {
            Waiter = g.Key, Orders = g.Select(b => b.OrderId).Distinct().Count(), Bills = g.Count(), Sales = g.Sum(b => b.GrandTotal),
            Guests = g.DistinctBy(b => b.OrderId).Sum(b => (int)b.GuestCount),
        }).ToList();
        var rows = data.OrderByDescending(d => d.Sales).Select(d => Row(("waiter", d.Waiter), ("orders", d.Orders), ("bills", d.Bills), ("guests", d.Guests),
            ("sales", d.Sales), ("averageBill", d.Bills == 0 ? 0m : Money.Round2(d.Sales / d.Bills)))).ToList();
        return new([new("waiter", "Waiter"), new("orders", "Orders", "number"), new("bills", "Bills", "number"), new("guests", "Guests", "number"),
            new("sales", "Sales", "money"), new("averageBill", "Average bill", "money")], rows, Totals(rows, "waiter", "orders", "bills", "guests", "sales"), ("waiter", "sales"));
    }

    /// <summary>Sales book by fiscal month (FR-RPT-03): every invoice, voids shown with zero value, credit notes as minus rows (gap C4).</summary>
    private async Task<ReportData> SalesRegisterAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var bills = await Bills(from, to).OrderBy(b => b.BillId)
            .Select(b => new { b.BillDate, b.InvoiceNo, b.BuyerName, b.BuyerPan, b.Status, b.GrandTotal, b.ExemptAmount, b.TaxableAmount, b.VatAmount })
            .ToListAsync(ct);
        var notes = await db.CreditNotes.AsNoTracking().Where(c => c.OutletId == current.OutletId && c.CreditDate >= from && c.CreditDate < to)
            .OrderBy(c => c.CreditNoteId)
            .Select(c => new { c.CreditDate, c.CreditNoteNo, c.Bill!.InvoiceNo, c.Bill.BuyerName, c.Bill.BuyerPan, c.TotalAmount, c.TaxableAmount, c.VatAmount })
            .ToListAsync(ct);
        var rows = bills.Select(b =>
            {
                var d = DateOnly.FromDateTime(clock.ToLocal(b.BillDate));
                var isVoid = b.Status == BillStatus.Void;
                return Row(("dateBs", NepaliCalendar.ToBs(d).ToString()), ("date", d.ToString("yyyy-MM-dd")), ("invoiceNo", b.InvoiceNo + (isVoid ? " (VOID)" : "")),
                    ("buyerName", b.BuyerName), ("buyerPan", b.BuyerPan), ("totalSales", isVoid ? 0m : b.GrandTotal),
                    ("nonTaxable", isVoid ? 0m : b.ExemptAmount), ("taxable", isVoid ? 0m : b.TaxableAmount), ("vat", isVoid ? 0m : b.VatAmount));
            })
            .Concat(notes.Select(n =>
            {
                var d = DateOnly.FromDateTime(clock.ToLocal(n.CreditDate));
                return Row(("dateBs", NepaliCalendar.ToBs(d).ToString()), ("date", d.ToString("yyyy-MM-dd")), ("invoiceNo", $"{n.CreditNoteNo} (against {n.InvoiceNo})"),
                    ("buyerName", n.BuyerName), ("buyerPan", n.BuyerPan), ("totalSales", -n.TotalAmount),
                    ("nonTaxable", -(n.TotalAmount - n.TaxableAmount - n.VatAmount)), ("taxable", -n.TaxableAmount), ("vat", -n.VatAmount));
            }))
            .OrderBy(r => (string)r["date"]!).ToList();
        return new([new("dateBs", "Date (BS)"), new("date", "Date (AD)", "date"), new("invoiceNo", "Invoice no."), new("buyerName", "Buyer"),
                new("buyerPan", "Buyer PAN"), new("totalSales", "Total sales", "money"), new("nonTaxable", "Non-taxable", "money"),
                new("taxable", "Taxable", "money"), new("vat", "VAT", "money")],
            rows, Totals(rows, "dateBs", "totalSales", "nonTaxable", "taxable", "vat"), null);
    }

    private async Task<ReportData> PurchaseRegisterAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var fromD = DateOnly.FromDateTime(clock.ToLocal(from));
        var toD = DateOnly.FromDateTime(clock.ToLocal(to));
        var pos = await db.PurchaseOrders.AsNoTracking()
            .Where(p => p.OutletId == current.OutletId && p.ReceivedDate >= fromD && p.ReceivedDate < toD)
            .OrderBy(p => p.ReceivedDate)
            .Select(p => new
            {
                p.ReceivedDate, p.PoNo, p.SupplierInvoiceNo, Supplier = p.Supplier!.Name, p.Supplier.PanVatNo, p.VatAmount,
                Value = p.Items.Sum(i => i.ReceivedQuantity * i.UnitCost),
            }).ToListAsync(ct);
        var rows = pos.Select(p => Row(("dateBs", NepaliCalendar.ToBs(p.ReceivedDate!.Value).ToString()), ("date", p.ReceivedDate.Value.ToString("yyyy-MM-dd")),
            ("supplierInvoiceNo", p.SupplierInvoiceNo), ("poNo", p.PoNo), ("supplier", p.Supplier), ("supplierPan", p.PanVatNo),
            ("totalPurchase", Money.Round2(p.Value) + p.VatAmount), ("taxable", Money.Round2(p.Value)), ("vat", p.VatAmount))).ToList();
        return new([new("dateBs", "Date (BS)"), new("date", "Date (AD)", "date"), new("supplierInvoiceNo", "Supplier invoice"), new("poNo", "PO no."),
                new("supplier", "Supplier"), new("supplierPan", "Supplier PAN"), new("totalPurchase", "Total purchase", "money"),
                new("taxable", "Taxable", "money"), new("vat", "Input VAT", "money")],
            rows, Totals(rows, "dateBs", "totalPurchase", "taxable", "vat"), null);
    }

    private async Task<ReportData> StockCurrentAsync(CancellationToken ct)
    {
        var items = await db.InventoryItems.AsNoTracking().Where(i => i.OutletId == current.OutletId).OrderBy(i => i.Name).ToListAsync(ct);
        var rows = items.Select(i => Row(("item", i.Name), ("unit", i.Unit), ("stock", i.CurrentStock), ("reorderLevel", i.ReorderLevel),
            ("averageCost", i.AverageCost), ("value", Money.Round2(Math.Max(i.CurrentStock, 0) * i.AverageCost)), ("status", i.IsLow ? "Low" : "OK"))).ToList();
        return new([new("item", "Item"), new("unit", "Unit"), new("stock", "Stock", "number"), new("reorderLevel", "Reorder level", "number"),
            new("averageCost", "Average cost", "money"), new("value", "Value", "money"), new("status", "Status")], rows, Totals(rows, "item", "value"), ("item", "value"));
    }

    private async Task<ReportData> StockMovementAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var items = await db.InventoryItems.AsNoTracking().Where(i => i.OutletId == current.OutletId)
            .Select(i => new { i.InventoryItemId, i.Name, i.Unit, i.CurrentStock }).ToListAsync(ct);
        var txns = await db.StockTransactions.AsNoTracking().Where(t => t.InventoryItem!.OutletId == current.OutletId && t.TxnDate >= from)
            .GroupBy(t => new { t.InventoryItemId, t.TxnType, InRange = t.TxnDate < to })
            .Select(g => new { g.Key.InventoryItemId, g.Key.TxnType, g.Key.InRange, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct);
        var rows = items.OrderBy(i => i.Name).Select(i =>
        {
            var mine = txns.Where(t => t.InventoryItemId == i.InventoryItemId).ToList();
            var since = mine.Sum(t => t.Qty);
            var opening = i.CurrentStock - since;
            decimal Q(StockTxnType type) => mine.Where(t => t.InRange && t.TxnType == type).Sum(t => t.Qty);
            var closing = opening + mine.Where(t => t.InRange).Sum(t => t.Qty);
            return Row(("item", i.Name), ("unit", i.Unit), ("opening", opening), ("purchase", Q(StockTxnType.Purchase)), ("sale", Q(StockTxnType.Sale)),
                ("wastage", Q(StockTxnType.Wastage)), ("adjustment", Q(StockTxnType.Adjustment)), ("returned", Q(StockTxnType.Return)), ("closing", closing));
        }).ToList();
        return new([new("item", "Item"), new("unit", "Unit"), new("opening", "Opening", "number"), new("purchase", "Purchased", "number"),
            new("sale", "Sold", "number"), new("wastage", "Wasted", "number"), new("adjustment", "Adjusted", "number"), new("returned", "Returned", "number"),
            new("closing", "Closing", "number")], rows, null, null);
    }

    private async Task<ReportData> WastageAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var data = await db.StockTransactions.AsNoTracking()
            .Where(t => t.InventoryItem!.OutletId == current.OutletId && t.TxnType == StockTxnType.Wastage && t.TxnDate >= from && t.TxnDate < to)
            .OrderBy(t => t.TxnDate)
            .Select(t => new
            {
                t.TxnDate, Item = t.InventoryItem!.Name, t.InventoryItem.Unit, t.Quantity, t.UnitCost, t.Reason,
                User = db.Users.Where(u => u.UserId == t.UserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(),
            }).ToListAsync(ct);
        var rows = data.Select(d => Row(("date", clock.ToLocal(d.TxnDate).ToString("yyyy-MM-dd HH:mm")), ("item", d.Item), ("unit", d.Unit),
            ("quantity", -d.Quantity), ("cost", Money.Round2(-d.Quantity * d.UnitCost)), ("reason", d.Reason), ("user", d.User))).ToList();
        return new([new("date", "Date"), new("item", "Item"), new("unit", "Unit"), new("quantity", "Qty", "number"), new("cost", "Cost", "money"),
            new("reason", "Reason"), new("user", "Recorded by")], rows, Totals(rows, "date", "cost"), ("item", "cost"));
    }

    /// <summary>Theoretical use (recipe × items sold) against actual stock out (sales, wastage, negative adjustments).</summary>
    private async Task<ReportData> ConsumptionAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var sold = await db.BillItems.AsNoTracking()
            .Where(i => i.Bill!.OutletId == current.OutletId && i.Bill.BillDate >= from && i.Bill.BillDate < to && i.Bill.Status == BillStatus.Paid)
            .GroupBy(i => i.OrderItem!.MenuItemId).Select(g => new { MenuItemId = g.Key, Qty = g.Sum(i => i.Quantity) }).ToListAsync(ct);
        var menuIds = sold.Select(s => s.MenuItemId).ToList();
        var recipes = await db.Recipes.AsNoTracking().Where(r => menuIds.Contains(r.MenuItemId)).ToListAsync(ct);
        var theoretical = recipes.GroupBy(r => r.InventoryItemId)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityPerServing * sold.First(s => s.MenuItemId == r.MenuItemId).Qty));
        var actual = await db.StockTransactions.AsNoTracking()
            .Where(t => t.InventoryItem!.OutletId == current.OutletId && t.TxnDate >= from && t.TxnDate < to && t.Quantity < 0
                        && (t.TxnType == StockTxnType.Sale || t.TxnType == StockTxnType.Wastage || t.TxnType == StockTxnType.Adjustment))
            .GroupBy(t => t.InventoryItemId).Select(g => new { g.Key, Qty = -g.Sum(t => t.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var items = await db.InventoryItems.AsNoTracking().Where(i => i.OutletId == current.OutletId).ToListAsync(ct);
        var rows = items.Where(i => theoretical.ContainsKey(i.InventoryItemId) || actual.ContainsKey(i.InventoryItemId)).OrderBy(i => i.Name).Select(i =>
        {
            var th = Money.Round3(theoretical.GetValueOrDefault(i.InventoryItemId));
            var ac = Money.Round3(actual.GetValueOrDefault(i.InventoryItemId));
            return Row(("item", i.Name), ("unit", i.Unit), ("theoretical", th), ("actual", ac), ("variance", ac - th),
                ("varianceCost", Money.Round2((ac - th) * i.AverageCost)));
        }).ToList();
        return new([new("item", "Item"), new("unit", "Unit"), new("theoretical", "Expected use", "number"), new("actual", "Actual use", "number"),
            new("variance", "Variance", "number"), new("varianceCost", "Variance cost", "money")], rows, Totals(rows, "item", "varianceCost"), ("item", "varianceCost"));
    }

    public async Task<DashboardSummaryDto> DashboardAsync(DateOnly? date, CancellationToken ct)
    {
        var day = date ?? clock.Today;
        var from = clock.ToUtc(day.ToDateTime(TimeOnly.MinValue));
        var to = from.AddDays(1);
        var live = Bills(from, to).Where(b => b.Status != BillStatus.Void);
        var bills = await live.Select(b => new { b.BillDate, b.GrandTotal }).ToListAsync(ct);
        var credit = await db.CreditNotes.Where(c => c.OutletId == current.OutletId && c.CreditDate >= from && c.CreditDate < to)
            .SumAsync(c => (decimal?)c.TotalAmount, ct) ?? 0;
        var sales = bills.Sum(b => b.GrandTotal) - credit;
        var yesterday = await Bills(from.AddDays(-1), from).Where(b => b.Status != BillStatus.Void).SumAsync(b => (decimal?)b.GrandTotal, ct) ?? 0;
        var tables = await db.Tables.AsNoTracking().Where(t => t.OutletId == current.OutletId).Select(t => t.Status).ToListAsync(ct);
        var openOrders = await db.Orders.CountAsync(o => o.OutletId == current.OutletId && (o.Status == OrderStatus.Open || o.Status == OrderStatus.Billed), ct);
        var top = await db.BillItems.AsNoTracking()
            .Where(i => i.Bill!.OutletId == current.OutletId && i.Bill.BillDate >= from && i.Bill.BillDate < to && i.Bill.Status != BillStatus.Void)
            .GroupBy(i => i.OrderItem!.MenuItem!.Name)
            .Select(g => new { Name = g.Key, Quantity = g.Sum(i => i.Quantity), Amount = g.Sum(i => i.Amount - i.DiscountAmount) })
            .OrderByDescending(t => t.Amount).Take(5)
            .ToListAsync(ct);
        var topItems = top.Select(t => new TopItemDto(t.Name, t.Quantity, t.Amount)).ToList();
        var hourly = bills.GroupBy(b => clock.ToLocal(b.BillDate).Hour).OrderBy(g => g.Key)
            .Select(g => new HourlySalesDto(g.Key, g.Sum(b => b.GrandTotal))).ToList();
        var split = await db.Payments.AsNoTracking()
            .Where(p => p.OutletId == current.OutletId && p.PaidAt >= from && p.PaidAt < to && p.Status == PaymentStatus.Success
                        && (p.Kind == PaymentKind.BillPayment || p.Kind == PaymentKind.Refund))
            .GroupBy(p => p.Method).Select(g => new { g.Key, Amount = g.Sum(p => p.Amount) }).ToListAsync(ct);
        var low = await db.InventoryItems.AsNoTracking().Where(i => i.OutletId == current.OutletId && i.CurrentStock <= i.ReorderLevel)
            .OrderBy(i => i.Name).Select(i => new LowStockDto(i.InventoryItemId, i.Name, i.CurrentStock, i.ReorderLevel, i.Unit)).ToListAsync(ct);
        return new DashboardSummaryDto(day, sales, bills.Count, bills.Count == 0 ? 0 : Money.Round2(bills.Sum(b => b.GrandTotal) / bills.Count),
            tables.Count(s => s == TableStatus.Occupied), tables.Count, openOrders, topItems, hourly,
            split.OrderBy(s => s.Key).Select(s => new MethodAmountDto(s.Key.ToString(), s.Amount)).ToList(), low, yesterday);
    }

    private sealed record ReportData(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<Dictionary<string, object?>> Rows,
        Dictionary<string, object?>? Totals, (string? Label, string? Value) Chart)
    {
        public ReportData(IReadOnlyList<ReportColumn> columns, IReadOnlyList<Dictionary<string, object?>> rows, Dictionary<string, object?>? totals, (string, string)? chart)
            : this(columns, rows, totals, chart.HasValue ? (chart.Value.Item1, chart.Value.Item2) : (null, null)) { }
    }
}
