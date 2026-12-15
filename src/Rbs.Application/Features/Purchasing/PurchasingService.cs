using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;
using Rbs.Domain.Services;

namespace Rbs.Application.Features.Purchasing;

public sealed record SupplierDto(int SupplierId, string Name, string? ContactPerson, string? Phone, string? Email, string? PanVatNo,
    string? Address, bool IsActive, bool AllOutlets);
public sealed record SaveSupplierRequest(string Name, string? ContactPerson, string? Phone, string? Email, string? PanVatNo, string? Address,
    bool IsActive, bool AllOutlets);
public sealed record PoItemDto(int PoItemId, int InventoryItemId, string ItemName, string Unit, decimal Quantity, decimal ReceivedQuantity,
    decimal UnitCost, decimal LineTotal);
public sealed record PurchaseOrderDto(int PurchaseOrderId, string PoNo, int SupplierId, string SupplierName, DateOnly OrderDate,
    DateOnly? ExpectedDate, PurchaseOrderStatus Status, string? SupplierInvoiceNo, DateOnly? ReceivedDate, decimal TotalAmount,
    decimal VatAmount, IReadOnlyList<PoItemDto> Items);
public sealed record PoLineInput(int InventoryItemId, decimal Quantity, decimal UnitCost);
public sealed record SavePurchaseOrderRequest(int SupplierId, DateOnly OrderDate, DateOnly? ExpectedDate, IReadOnlyList<PoLineInput> Items, bool PlaceOrder);
public sealed record ReceiveLineInput(int PoItemId, decimal Quantity, decimal? UnitCost);
public sealed record ReceiveGoodsRequest(IReadOnlyList<ReceiveLineInput> Lines, string? SupplierInvoiceNo, decimal? VatAmount);

public sealed class SaveSupplierRequestValidator : AbstractValidator<SaveSupplierRequest>
{
    public SaveSupplierRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ContactPerson).MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(20);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(150).When(x => !string.IsNullOrEmpty(x.Email));
        RuleFor(x => x.PanVatNo).Matches("^[0-9]{9}$").When(x => !string.IsNullOrEmpty(x.PanVatNo)).WithMessage("PAN/VAT must be 9 digits.");
        RuleFor(x => x.Address).MaximumLength(250);
    }
}

public sealed class SavePurchaseOrderRequestValidator : AbstractValidator<SavePurchaseOrderRequest>
{
    public SavePurchaseOrderRequestValidator()
    {
        RuleFor(x => x.SupplierId).GreaterThan(0);
        RuleFor(x => x.ExpectedDate).GreaterThanOrEqualTo(x => x.OrderDate).When(x => x.ExpectedDate.HasValue);
        RuleFor(x => x.Items).NotEmpty().WithMessage("Add at least one line.");
        RuleFor(x => x.Items).Must(i => i.Select(x => x.InventoryItemId).Distinct().Count() == i.Count).WithMessage("Each item may appear once.");
        RuleForEach(x => x.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.InventoryItemId).GreaterThan(0);
            i.RuleFor(x => x.Quantity).GreaterThan(0).PrecisionScale(18, 3, true);
            i.RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        });
    }
}

public sealed class ReceiveGoodsRequestValidator : AbstractValidator<ReceiveGoodsRequest>
{
    public ReceiveGoodsRequestValidator()
    {
        RuleFor(x => x.Lines).NotEmpty();
        RuleForEach(x => x.Lines).ChildRules(l =>
        {
            l.RuleFor(x => x.PoItemId).GreaterThan(0);
            l.RuleFor(x => x.Quantity).GreaterThanOrEqualTo(0).PrecisionScale(18, 3, true);
            l.RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0).When(x => x.UnitCost.HasValue);
        });
        RuleFor(x => x.Lines).Must(l => l.Any(x => x.Quantity > 0)).WithMessage("Enter a received quantity.");
        RuleFor(x => x.SupplierInvoiceNo).MaximumLength(30);
        RuleFor(x => x.VatAmount).GreaterThanOrEqualTo(0).When(x => x.VatAmount.HasValue);
    }
}

/// <summary>Suppliers, purchase orders and receiving goods (FR-INV-05).</summary>
public sealed class PurchasingService(IRbsDbContext db, ICurrentUser current, IClock clock, ISequenceService sequences, OutletService outlets)
{
    public async Task<IReadOnlyList<SupplierDto>> SuppliersAsync(CancellationToken ct) =>
        await db.Suppliers.AsNoTracking().Where(s => s.OutletId == null || s.OutletId == current.OutletId).OrderBy(s => s.Name)
            .Select(s => new SupplierDto(s.SupplierId, s.Name, s.ContactPerson, s.Phone, s.Email, s.PanVatNo, s.Address, s.IsActive, s.OutletId == null))
            .ToListAsync(ct);

    public async Task<SupplierDto> SaveSupplierAsync(int? id, SaveSupplierRequest r, CancellationToken ct)
    {
        var s = id is null ? db.Suppliers.Add(new Supplier()).Entity
            : await db.Suppliers.FirstOrDefaultAsync(x => x.SupplierId == id && (x.OutletId == null || x.OutletId == current.OutletId), ct)
              ?? throw new NotFoundException("Supplier", id);
        s.OutletId = r.AllOutlets ? null : current.OutletId;
        s.Name = r.Name.Trim();
        s.ContactPerson = r.ContactPerson;
        s.Phone = r.Phone;
        s.Email = r.Email;
        s.PanVatNo = r.PanVatNo;
        s.Address = r.Address;
        s.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return (await SuppliersAsync(ct)).First(x => x.SupplierId == s.SupplierId);
    }

    private IQueryable<PurchaseOrder> Query() => db.PurchaseOrders.AsNoTracking().Include(p => p.Supplier)
        .Include(p => p.Items).ThenInclude(i => i.InventoryItem).Where(p => p.OutletId == current.OutletId);

    private static PurchaseOrderDto Map(PurchaseOrder p) => new(p.PurchaseOrderId, p.PoNo, p.SupplierId, p.Supplier!.Name, p.OrderDate,
        p.ExpectedDate, p.Status, p.SupplierInvoiceNo, p.ReceivedDate, p.TotalAmount, p.VatAmount,
        p.Items.OrderBy(i => i.PoItemId).Select(i => new PoItemDto(i.PoItemId, i.InventoryItemId, i.InventoryItem!.Name, i.InventoryItem.Unit,
            i.Quantity, i.ReceivedQuantity, i.UnitCost, i.LineTotal)).ToList());

    public async Task<IReadOnlyList<PurchaseOrderDto>> ListAsync(PurchaseOrderStatus? status, CancellationToken ct)
    {
        var q = Query();
        if (status.HasValue) q = q.Where(p => p.Status == status);
        return (await q.OrderByDescending(p => p.OrderDate).ThenByDescending(p => p.PurchaseOrderId).Take(500).ToListAsync(ct)).Select(Map).ToList();
    }

    public async Task<PurchaseOrderDto> GetAsync(int id, CancellationToken ct) =>
        Map(await Query().FirstOrDefaultAsync(p => p.PurchaseOrderId == id, ct) ?? throw new NotFoundException("Purchase order", id));

    public async Task<PurchaseOrderDto> SaveAsync(int? id, SavePurchaseOrderRequest r, CancellationToken ct)
    {
        if (!await db.Suppliers.AnyAsync(s => s.SupplierId == r.SupplierId && s.IsActive && (s.OutletId == null || s.OutletId == current.OutletId), ct))
            throw new DomainException("Supplier not found.");
        var ids = r.Items.Select(i => i.InventoryItemId).ToList();
        if (await db.InventoryItems.CountAsync(i => ids.Contains(i.InventoryItemId) && i.OutletId == current.OutletId, ct) != ids.Count)
            throw new DomainException("One or more items were not found.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        PurchaseOrder po;
        if (id is null)
        {
            var fy = NepaliCalendar.FiscalYear(r.OrderDate);
            var no = await sequences.NextAsync(current.OutletId, SequenceKeys.PurchaseOrder, fy, ct);
            po = new PurchaseOrder { OutletId = current.OutletId, PoNo = $"PO-{no:D5}", Status = PurchaseOrderStatus.Draft };
            db.PurchaseOrders.Add(po);
        }
        else
        {
            po = await db.PurchaseOrders.Include(p => p.Items).FirstOrDefaultAsync(p => p.PurchaseOrderId == id && p.OutletId == current.OutletId, ct)
                 ?? throw new NotFoundException("Purchase order", id);
            if (po.Status != PurchaseOrderStatus.Draft) throw new DomainException("Only a draft purchase order can be edited.");
            db.PurchaseOrderItems.RemoveRange(po.Items);
            po.Items.Clear();
        }
        po.SupplierId = r.SupplierId;
        po.OrderDate = r.OrderDate;
        po.ExpectedDate = r.ExpectedDate;
        foreach (var line in r.Items)
            po.Items.Add(new PurchaseOrderItem
            {
                InventoryItemId = line.InventoryItemId, Quantity = line.Quantity, UnitCost = line.UnitCost, LineTotal = Money.Round2(line.Quantity * line.UnitCost),
            });
        po.TotalAmount = po.Items.Sum(i => i.LineTotal);
        if (r.PlaceOrder) po.Status = PurchaseOrderStatus.Ordered;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(po.PurchaseOrderId, ct);
    }

    public async Task<PurchaseOrderDto> SetStatusAsync(int id, PurchaseOrderStatus status, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.FirstOrDefaultAsync(p => p.PurchaseOrderId == id && p.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Purchase order", id);
        var allowed = (po.Status, status) switch
        {
            (PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered) => true,
            (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Ordered, PurchaseOrderStatus.Cancelled) => true,
            (PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.Received) => true, // close short
            _ => false,
        };
        if (!allowed) throw new DomainException($"A {po.Status} purchase order cannot become {status}.");
        po.Status = status;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Receives goods in full or part: stock goes up and the weighted average cost is updated (FR-INV-05).</summary>
    public async Task<PurchaseOrderDto> ReceiveAsync(int id, ReceiveGoodsRequest r, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.Include(p => p.Items).ThenInclude(i => i.InventoryItem)
            .FirstOrDefaultAsync(p => p.PurchaseOrderId == id && p.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Purchase order", id);
        if (po.Status is not (PurchaseOrderStatus.Ordered or PurchaseOrderStatus.PartiallyReceived))
            throw new DomainException("Only an ordered purchase order can be received.");
        var settings = await outlets.GetSettingsAsync(po.OutletId, ct);
        var now = clock.UtcNow;
        decimal receivedValue = 0;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var line in r.Lines.Where(l => l.Quantity > 0))
        {
            var item = po.Items.FirstOrDefault(i => i.PoItemId == line.PoItemId) ?? throw new DomainException("A line is not on this purchase order.");
            var open = item.Quantity - item.ReceivedQuantity;
            if (line.Quantity > open) throw new DomainException($"Only {open:0.###} {item.InventoryItem!.Unit} of {item.InventoryItem.Name} is still due.");
            var cost = line.UnitCost ?? item.UnitCost;
            item.InventoryItem!.Receive(line.Quantity, cost);
            item.ReceivedQuantity += line.Quantity;
            receivedValue += Money.Round2(line.Quantity * cost);
            db.StockTransactions.Add(new StockTransaction
            {
                InventoryItemId = item.InventoryItemId, TxnType = StockTxnType.Purchase, Quantity = line.Quantity, UnitCost = cost,
                ReferenceType = nameof(PurchaseOrder), ReferenceId = po.PurchaseOrderId, TxnDate = now, UserId = current.UserId,
            });
        }
        po.VatAmount += r.VatAmount ?? Money.Round2(receivedValue * settings.VatRate / 100);
        po.SupplierInvoiceNo = string.IsNullOrWhiteSpace(r.SupplierInvoiceNo) ? po.SupplierInvoiceNo : r.SupplierInvoiceNo.Trim();
        po.ReceivedDate = clock.Today;
        po.Status = po.Items.All(i => i.ReceivedQuantity >= i.Quantity) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartiallyReceived;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Stock changed while receiving. Try again.");
        }
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }
}
