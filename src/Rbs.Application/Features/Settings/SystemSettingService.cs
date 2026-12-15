using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Settings;

/// <param name="OutletValue">This outlet's override, if any.</param>
/// <param name="EffectiveValue">What the system uses at this outlet: the override, else the global value, else the default.</param>
public sealed record SystemSettingDto(string Key, SettingType Type, string Description, string DefaultValue, string? GlobalValue,
    bool OutletOverridable, string? OutletValue, string EffectiveValue, int? Min, int? Max);

/// <param name="ForOutlet">true: override for the current outlet only; false: the global value (admins only).</param>
public sealed record SaveSystemSettingRequest(string Value, bool ForOutlet);

public sealed class SaveSystemSettingRequestValidator : AbstractValidator<SaveSystemSettingRequest>
{
    public SaveSystemSettingRequestValidator() => RuleFor(x => x.Value).NotEmpty().MaximumLength(500);
}

/// <summary>
/// Global settings with optional per-outlet overrides. Reads are cached per tenant and outlet; any change bumps a
/// version so every outlet's cached copy is refreshed. Global values can only be changed by an admin; outlet overrides
/// by anyone with settings.manage (checked by the controller).
/// </summary>
public sealed class SystemSettingService(
    IRbsDbContext db, ICurrentUser current, IMemoryCache cache, ITenantContext tenant, PermissionService permissions)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private string VersionKey => $"{tenant.TenantCode}:settings:version";

    public async Task<bool> GetBoolAsync(string key, CancellationToken ct) => bool.Parse(await GetAsync(key, ct));

    public async Task<int> GetIntAsync(string key, CancellationToken ct) => int.Parse(await GetAsync(key, ct), CultureInfo.InvariantCulture);

    /// <summary>The effective value at the current outlet (outlet 0, e.g. during sign-in, sees only global values).</summary>
    public async Task<string> GetAsync(string key, CancellationToken ct)
    {
        var def = Definition(key);
        var values = await ValuesAsync(current.IsAuthenticated ? current.OutletId : 0, ct);
        return (def.OutletOverride ? values.Outlet.GetValueOrDefault(key) : null) ?? values.Global.GetValueOrDefault(key) ?? def.Default;
    }

    public async Task<IReadOnlyList<SystemSettingDto>> ListAsync(CancellationToken ct)
    {
        var values = await ValuesAsync(current.OutletId, ct);
        return SystemSettingKeys.All.Values.OrderBy(d => d.Key).Select(d => ToDto(d, values)).ToList();
    }

    public async Task<SystemSettingDto> SetAsync(string key, SaveSystemSettingRequest r, CancellationToken ct)
    {
        var def = Definition(key);
        var value = Normalise(def, r.Value);
        if (r.ForOutlet && !def.OutletOverride) throw new DomainException($"'{key}' applies to all outlets; it has no outlet override.");
        if (!r.ForOutlet && !await permissions.IsSuperAdminAsync(ct))
            throw new ForbiddenException("Only an admin can change a setting for all outlets. Set an override for this outlet instead.");
        int? outletId = r.ForOutlet ? current.OutletId : null;
        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key && s.OutletId == outletId, ct);
        if (row is null) db.SystemSettings.Add(row = new SystemSetting { Key = key, OutletId = outletId });
        row.Value = value;
        await db.SaveChangesAsync(ct);
        Invalidate();
        return ToDto(def, await ValuesAsync(current.OutletId, ct));
    }

    /// <summary>Removes the current outlet's override, so the global value applies again.</summary>
    public async Task<SystemSettingDto> ClearOutletOverrideAsync(string key, CancellationToken ct)
    {
        var def = Definition(key);
        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key && s.OutletId == current.OutletId, ct);
        if (row is not null)
        {
            db.SystemSettings.Remove(row);
            await db.SaveChangesAsync(ct);
            Invalidate();
        }
        return ToDto(def, await ValuesAsync(current.OutletId, ct));
    }

    private static SettingDefinition Definition(string key) =>
        SystemSettingKeys.All.GetValueOrDefault(key) ?? throw new NotFoundException("Setting", key);

    private static string Normalise(SettingDefinition def, string raw)
    {
        raw = raw.Trim();
        switch (def.Type)
        {
            case SettingType.Bool:
                return bool.TryParse(raw, out var b) ? (b ? "true" : "false") : throw new DomainException($"'{def.Key}' must be true or false.");
            case SettingType.Int:
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) throw new DomainException($"'{def.Key}' must be a whole number.");
                if (n < def.Min || n > def.Max) throw new DomainException($"'{def.Key}' must be between {def.Min} and {def.Max}.");
                return n.ToString(CultureInfo.InvariantCulture);
            default:
                return raw;
        }
    }

    private static SystemSettingDto ToDto(SettingDefinition d, (Dictionary<string, string> Global, Dictionary<string, string> Outlet) v)
    {
        var global = v.Global.GetValueOrDefault(d.Key);
        var outlet = d.OutletOverride ? v.Outlet.GetValueOrDefault(d.Key) : null;
        return new SystemSettingDto(d.Key, d.Type, d.Description, d.Default, global, d.OutletOverride, outlet, outlet ?? global ?? d.Default, d.Min, d.Max);
    }

    /// <summary>Global values and this outlet's overrides, from one query, cached until the next change.</summary>
    private async Task<(Dictionary<string, string> Global, Dictionary<string, string> Outlet)> ValuesAsync(int outletId, CancellationToken ct)
    {
        var version = cache.GetOrCreate(VersionKey, _ => 0);
        var key = $"{tenant.TenantCode}:settings:{version}:{outletId}";
        if (cache.TryGetValue(key, out (Dictionary<string, string>, Dictionary<string, string>) hit)) return hit;
        var rows = await db.SystemSettings.AsNoTracking().Where(s => s.OutletId == null || s.OutletId == outletId)
            .Select(s => new { s.Key, s.OutletId, s.Value }).ToListAsync(ct);
        var values = (rows.Where(r => r.OutletId == null).ToDictionary(r => r.Key, r => r.Value),
                      rows.Where(r => r.OutletId != null).ToDictionary(r => r.Key, r => r.Value));
        cache.Set(key, values, CacheFor);
        return values;
    }

    private void Invalidate() => cache.Set(VersionKey, cache.GetOrCreate(VersionKey, _ => 0) + 1);
}
