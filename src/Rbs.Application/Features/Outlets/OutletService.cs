using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Services;

namespace Rbs.Application.Features.Outlets;

/// <summary>Outlet settings, kitchen stations, printers, taxes and discount schemes (FR-ADM-01, gap I8).</summary>
public sealed class OutletService(IRbsDbContext db, ICurrentUser current, IClock clock, IMemoryCache cache)
{
    private static string Key(int outletId) => $"outlet-settings:{outletId}";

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

    // ---- Kitchen stations ----
    public async Task<IReadOnlyList<KitchenStationDto>> StationsAsync(CancellationToken ct) =>
        await db.KitchenStations.AsNoTracking().Where(s => s.OutletId == current.OutletId).OrderBy(s => s.Name)
            .Select(s => new KitchenStationDto(s.KitchenStationId, s.Code, s.Name, s.IsActive)).ToListAsync(ct);

    public async Task<KitchenStationDto> SaveStationAsync(int? id, SaveKitchenStationRequest r, CancellationToken ct)
    {
        var code = r.Code.Trim();
        if (await db.KitchenStations.AnyAsync(s => s.OutletId == current.OutletId && s.Code == code && s.KitchenStationId != id, ct))
            throw new ConflictException($"Station code '{code}' already exists.");
        var st = id is null
            ? db.KitchenStations.Add(new KitchenStation { OutletId = current.OutletId }).Entity
            : await db.KitchenStations.FirstOrDefaultAsync(s => s.KitchenStationId == id && s.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Kitchen station", id);
        st.Code = code;
        st.Name = r.Name.Trim();
        st.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return new KitchenStationDto(st.KitchenStationId, st.Code, st.Name, st.IsActive);
    }

    // ---- Printers ----
    public async Task<IReadOnlyList<PrinterDto>> PrintersAsync(CancellationToken ct) =>
        await db.Printers.AsNoTracking().Where(p => p.OutletId == current.OutletId).OrderBy(p => p.Name)
            .Select(p => new PrinterDto(p.PrinterId, p.Name, p.Address, p.KitchenStationId, p.KitchenStation != null ? p.KitchenStation.Name : null, p.PaperWidthMm, p.IsActive))
            .ToListAsync(ct);

    public async Task<PrinterDto> SavePrinterAsync(int? id, SavePrinterRequest r, CancellationToken ct)
    {
        if (r.KitchenStationId.HasValue && !await db.KitchenStations.AnyAsync(s => s.KitchenStationId == r.KitchenStationId && s.OutletId == current.OutletId, ct))
            throw new DomainException("Kitchen station not found.");
        var p = id is null
            ? db.Printers.Add(new Printer { OutletId = current.OutletId }).Entity
            : await db.Printers.FirstOrDefaultAsync(x => x.PrinterId == id && x.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Printer", id);
        p.Name = r.Name.Trim();
        p.Address = r.Address;
        p.KitchenStationId = r.KitchenStationId;
        p.PaperWidthMm = r.PaperWidthMm;
        p.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return (await PrintersAsync(ct)).First(x => x.PrinterId == p.PrinterId);
    }

    public async Task DeletePrinterAsync(int id, CancellationToken ct)
    {
        var p = await db.Printers.FirstOrDefaultAsync(x => x.PrinterId == id && x.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Printer", id);
        p.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    // ---- Taxes (shared across outlets, gap I9) ----
    public async Task<IReadOnlyList<TaxDto>> TaxesAsync(CancellationToken ct) =>
        await db.Taxes.AsNoTracking().OrderBy(t => t.Name)
            .Select(t => new TaxDto(t.TaxId, t.Name, t.Rate, t.IsInclusive, t.EffectiveFrom, t.EffectiveTo, t.IsActive)).ToListAsync(ct);

    public async Task<TaxDto> SaveTaxAsync(int? id, SaveTaxRequest r, CancellationToken ct)
    {
        var t = id is null ? db.Taxes.Add(new Tax()).Entity : await db.Taxes.FindAsync([id], ct) ?? throw new NotFoundException("Tax", id);
        t.Name = r.Name.Trim();
        t.Rate = r.Rate;
        t.IsInclusive = r.IsInclusive;
        t.EffectiveFrom = r.EffectiveFrom;
        t.EffectiveTo = r.EffectiveTo;
        t.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return new TaxDto(t.TaxId, t.Name, t.Rate, t.IsInclusive, t.EffectiveFrom, t.EffectiveTo, t.IsActive);
    }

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
