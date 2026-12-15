using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Services;

namespace Rbs.Application.Features.Outlets;

/// <summary>Outlet settings, kitchen stations, printers, taxes and discount schemes (FR-ADM-01, gap I8).</summary>
public sealed class OutletService(IRbsDbContext db, ICurrentUser current, IClock clock, IMemoryCache cache, ITenantContext tenant)
{
    private string Key(int outletId) => $"{tenant.TenantCode}:outlet-settings:{outletId}";

    /// <summary>Cached outlet settings (NFR-PERF-04); refreshed whenever they are saved.</summary>
    public async Task<OutletSettingsDto> GetSettingsAsync(int outletId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(outletId), out OutletSettingsDto? dto) && dto is not null) return dto;
        var o = await db.Outlets.AsNoTracking().Include(x => x.Settings).FirstOrDefaultAsync(x => x.OutletId == outletId, ct)
                ?? throw new NotFoundException("Outlet", outletId);
        var s = o.Settings ?? new OutletSettings();
        dto = new OutletSettingsDto(o.OutletId, o.Name, o.Address, o.Phone, o.PanVatNo, o.VatRate, o.ServiceChargeRate, o.CurrencyCode,
            s.ReceiptHeader, s.ReceiptFooter, s.DiscountApprovalLimitPct, s.ReservationSlotMinutes, s.NoShowAfterMinutes,
            s.LoyaltyPointsPer100, s.LoyaltyPointValue, s.KotAmberMinutes, s.KotRedMinutes, NepaliCalendar.FiscalYear(clock.Today));
        cache.Set(Key(outletId), dto, TimeSpan.FromMinutes(10));
        return dto;
    }

    public Task<OutletSettingsDto> CurrentAsync(CancellationToken ct = default) => GetSettingsAsync(current.OutletId, ct);

    public async Task<OutletSettingsDto> SaveSettingsAsync(SaveOutletSettingsRequest r, CancellationToken ct)
    {
        var o = await db.Outlets.Include(x => x.Settings).FirstAsync(x => x.OutletId == current.OutletId, ct);
        o.Name = r.Name.Trim();
        o.Address = r.Address;
        o.Phone = r.Phone;
        o.PanVatNo = r.PanVatNo;
        o.VatRate = r.VatRate;
        o.ServiceChargeRate = r.ServiceChargeRate;
        o.Settings ??= new OutletSettings { OutletId = o.OutletId };
        var s = o.Settings;
        s.ReceiptHeader = r.ReceiptHeader;
        s.ReceiptFooter = r.ReceiptFooter;
        s.DiscountApprovalLimitPct = r.DiscountApprovalLimitPct;
        s.ReservationSlotMinutes = r.ReservationSlotMinutes;
        s.NoShowAfterMinutes = r.NoShowAfterMinutes;
        s.LoyaltyPointsPer100 = r.LoyaltyPointsPer100;
        s.LoyaltyPointValue = r.LoyaltyPointValue;
        s.KotAmberMinutes = r.KotAmberMinutes;
        s.KotRedMinutes = r.KotRedMinutes;
        await db.SaveChangesAsync(ct);
        cache.Remove(Key(o.OutletId));
        return await GetSettingsAsync(o.OutletId, ct);
    }

    public async Task<OutletSettingsDto> CreateOutletAsync(CreateOutletRequest r, CancellationToken ct)
    {
        var outlet = new Outlet { Name = r.Name.Trim(), Address = r.Address, Phone = r.Phone, PanVatNo = r.PanVatNo };
        outlet.Settings = new OutletSettings();
        db.Outlets.Add(outlet);
        await db.SaveChangesAsync(ct);
        return await GetSettingsAsync(outlet.OutletId, ct);
    }

    // Kitchen stations, printers and taxes: generic CRUD in KitchenStationService, PrinterService and TaxService.

    // ---- Discount schemes (OutletId NULL = all outlets, gap I9) ----
    public async Task<IReadOnlyList<DiscountDto>> DiscountsAsync(bool activeOnly, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var q = db.Discounts.AsNoTracking().Where(d => d.OutletId == null || d.OutletId == current.OutletId);
        if (activeOnly) q = q.Where(d => d.IsActive && d.ValidFrom <= now && (d.ValidTo == null || d.ValidTo >= now));
        return await q.OrderBy(d => d.Name).Select(d => new DiscountDto(d.DiscountId, d.OutletId, d.Name, d.Code, d.DiscountType, d.Value,
            d.MinBillAmount, d.MaxDiscountAmount, d.ValidFrom, d.ValidTo, d.RequiresApproval, d.IsActive)).ToListAsync(ct);
    }

    public async Task<DiscountDto> SaveDiscountAsync(int? id, SaveDiscountRequest r, CancellationToken ct)
    {
        var code = string.IsNullOrWhiteSpace(r.Code) ? null : r.Code.Trim().ToUpperInvariant();
        if (code is not null && await db.Discounts.IgnoreQueryFilters().AnyAsync(d => d.Code == code && d.DiscountId != id, ct))
            throw new ConflictException($"Coupon code '{code}' is already used.");
        var d = id is null
            ? db.Discounts.Add(new Discount()).Entity
            : await db.Discounts.FirstOrDefaultAsync(x => x.DiscountId == id && (x.OutletId == null || x.OutletId == current.OutletId), ct) ?? throw new NotFoundException("Discount", id);
        d.OutletId = r.AllOutlets ? null : current.OutletId;
        d.Name = r.Name.Trim();
        d.Code = code;
        d.DiscountType = r.DiscountType;
        d.Value = r.Value;
        d.MinBillAmount = r.MinBillAmount;
        d.MaxDiscountAmount = r.MaxDiscountAmount;
        d.ValidFrom = r.ValidFrom;
        d.ValidTo = r.ValidTo;
        d.RequiresApproval = r.RequiresApproval;
        d.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return (await DiscountsAsync(false, ct)).First(x => x.DiscountId == d.DiscountId);
    }
}
