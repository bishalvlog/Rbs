using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Settings;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Inventory;

public sealed record InventoryItemDto(int InventoryItemId, string Name, string Unit, decimal CurrentStock, decimal ReorderLevel,
    decimal AverageCost, decimal StockValue, bool IsLow, string RowVersion);
public sealed record SaveInventoryItemRequest(string Name, string Unit, decimal ReorderLevel, decimal AverageCost, decimal? OpeningStock, string? RowVersion);
public sealed record StockAdjustmentRequest(int InventoryItemId, StockTxnType Type, decimal Quantity, string Reason, string? RowVersion);
public sealed record StockTransactionDto(long StockTxnId, int InventoryItemId, string ItemName, string Unit, StockTxnType TxnType, decimal Quantity,
    decimal UnitCost, string? ReferenceType, int? ReferenceId, string? Reason, DateTime TxnDate, string UserName);

public sealed class SaveInventoryItemRequestValidator : AbstractValidator<SaveInventoryItemRequest>
{
    public SaveInventoryItemRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(10);
        RuleFor(x => x.ReorderLevel).GreaterThanOrEqualTo(0).PrecisionScale(18, 3, true);
        RuleFor(x => x.AverageCost).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.OpeningStock).GreaterThanOrEqualTo(0).PrecisionScale(18, 3, true).When(x => x.OpeningStock.HasValue);
    }
}

public sealed class StockAdjustmentRequestValidator : AbstractValidator<StockAdjustmentRequest>
{
    public StockAdjustmentRequestValidator()
    {
        RuleFor(x => x.InventoryItemId).GreaterThan(0);
        RuleFor(x => x.Type).Must(t => t is StockTxnType.Wastage or StockTxnType.Adjustment).WithMessage("Type must be Wastage or Adjustment.");
        RuleFor(x => x.Quantity).NotEqual(0).PrecisionScale(18, 3, true);
        RuleFor(x => x.Quantity).GreaterThan(0).When(x => x.Type == StockTxnType.Wastage).WithMessage("Enter the wasted quantity as a positive number.");
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
    }
}

/// <summary>Inventory items, wastage and adjustments, low-stock alerts (FR-INV-01, 03, 04).</summary>
public sealed class InventoryService(IRbsDbContext db, ICurrentUser current, IClock clock, IRealtimeNotifier notifier, SystemSettingService settings)
{
    private static InventoryItemDto Map(InventoryItem i) => new(i.InventoryItemId, i.Name, i.Unit, i.CurrentStock, i.ReorderLevel, i.AverageCost,
        Money.Round2(Math.Max(i.CurrentStock, 0) * i.AverageCost), i.IsLow, Convert.ToBase64String(i.RowVersion));

    public async Task<IReadOnlyList<InventoryItemDto>> ListAsync(string? search, bool lowOnly, CancellationToken ct)
    {
        var q = db.InventoryItems.AsNoTracking().Where(i => i.OutletId == current.OutletId);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(i => i.Name.Contains(search.Trim()));
        if (lowOnly) q = q.Where(i => i.CurrentStock <= i.ReorderLevel);
        return (await q.OrderBy(i => i.Name).ToListAsync(ct)).Select(Map).ToList();
    }

    public async Task<InventoryItemDto> GetAsync(int id, CancellationToken ct) => Map(await FindAsync(id, ct, track: false));

    public async Task<InventoryItemDto> SaveAsync(int? id, SaveInventoryItemRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.InventoryItems.AnyAsync(i => i.OutletId == current.OutletId && i.Name == name && i.InventoryItemId != id, ct))
            throw new ConflictException($"{name} already exists.");
        InventoryItem item;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (id is null)
        {
            item = new InventoryItem { OutletId = current.OutletId, CurrentStock = r.OpeningStock ?? 0 };
            db.InventoryItems.Add(item);
        }
        else
        {
            item = await FindAsync(id.Value, ct);
            if (!string.IsNullOrEmpty(r.RowVersion)) db.SetOriginalRowVersion(item, Convert.FromBase64String(r.RowVersion));
        }
        item.Name = name;
        item.Unit = r.Unit.Trim();
        item.ReorderLevel = r.ReorderLevel;
        item.AverageCost = r.AverageCost;
        await SaveChangesAsync(ct);
        if (id is null && item.CurrentStock > 0)
        {
            db.StockTransactions.Add(new StockTransaction
            {
                InventoryItemId = item.InventoryItemId, TxnType = StockTxnType.Adjustment, Quantity = item.CurrentStock, UnitCost = item.AverageCost,
                Reason = "Opening stock", TxnDate = clock.UtcNow, UserId = current.UserId,
            });
            await SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return await GetAsync(item.InventoryItemId, ct);
    }

    /// <summary>Records wastage (out) or a signed adjustment with a reason (FR-INV-03).</summary>
    public async Task<InventoryItemDto> AdjustAsync(StockAdjustmentRequest r, CancellationToken ct)
    {
        var item = await FindAsync(r.InventoryItemId, ct);
        if (!string.IsNullOrEmpty(r.RowVersion)) db.SetOriginalRowVersion(item, Convert.FromBase64String(r.RowVersion));
        var qty = r.Type == StockTxnType.Wastage ? -Math.Abs(r.Quantity) : r.Quantity;
        if (item.CurrentStock + qty < 0 && !await settings.GetBoolAsync(SystemSettingKeys.AllowNegativeStock, ct))
            throw new DomainException($"Only {item.CurrentStock:0.###} {item.Unit} in stock.");
        var wasLow = item.IsLow;
        item.CurrentStock += qty;
        db.StockTransactions.Add(new StockTransaction
        {
            InventoryItemId = item.InventoryItemId, TxnType = r.Type, Quantity = qty, UnitCost = item.AverageCost, Reason = r.Reason.Trim(),
            ReferenceType = "Adjustment", TxnDate = clock.UtcNow, UserId = current.UserId,
        });
        await SaveChangesAsync(ct);
        if (!wasLow && item.IsLow)
            await notifier.LowStock(current.OutletId, new { item.InventoryItemId, item.Name, item.CurrentStock, item.ReorderLevel, item.Unit });
        return Map(item);
    }

    public async Task<PagedResult<StockTransactionDto>> TransactionsAsync(int? itemId, StockTxnType? type, DateOnly? from, DateOnly? to,
        PageQuery page, CancellationToken ct)
    {
        var q = db.StockTransactions.AsNoTracking().Where(t => t.InventoryItem!.OutletId == current.OutletId);
        if (itemId.HasValue) q = q.Where(t => t.InventoryItemId == itemId);
        if (type.HasValue) q = q.Where(t => t.TxnType == type);
        if (from.HasValue) q = q.Where(t => t.TxnDate >= clock.ToUtc(from.Value.ToDateTime(TimeOnly.MinValue)));
        if (to.HasValue) q = q.Where(t => t.TxnDate < clock.ToUtc(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(t => t.TxnDate).ThenByDescending(t => t.StockTxnId).Skip(page.Skip).Take(page.SafeSize)
            .Select(t => new StockTransactionDto(t.StockTxnId, t.InventoryItemId, t.InventoryItem!.Name, t.InventoryItem.Unit, t.TxnType, t.Quantity,
                t.UnitCost, t.ReferenceType, t.ReferenceId, t.Reason, t.TxnDate,
                db.Users.Where(u => u.UserId == t.UserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault() ?? ""))
            .ToListAsync(ct);
        return new PagedResult<StockTransactionDto>(rows, total, page.SafePage, page.SafeSize);
    }

    private async Task<InventoryItem> FindAsync(int id, CancellationToken ct, bool track = true)
    {
        var q = track ? db.InventoryItems : db.InventoryItems.AsNoTracking();
        return await q.FirstOrDefaultAsync(i => i.InventoryItemId == id && i.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Inventory item", id);
    }

    private async Task SaveChangesAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This stock item was changed by someone else."); }
    }
}
