using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Rbs.Application.Abstractions;
using Rbs.Application.Features.Reports;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Outlets;

/// <summary>
/// Per-outlet sidebar menu and reports-list layout, stored as JSON in OutletSettings.LayoutJson. Purely presentational:
/// it never grants or removes permissions.
/// </summary>
public sealed class LayoutSettingsService(IRbsDbContext db, ICurrentUser current, IMemoryCache cache, ITenantContext tenant,
    ILogger<LayoutSettingsService> log)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly LayoutSettingsDto Empty = new([], []);

    internal static string LayoutKey(string tenantCode, int outletId) => $"{tenantCode}:outlet-layout:{outletId}";
    private string Key(int outletId) => LayoutKey(tenant.TenantCode, outletId);

    /// <summary>The current outlet's layout; empty lists when it never saved one. Cached, refreshed on save.</summary>
    public async Task<LayoutSettingsDto> GetLayoutAsync(CancellationToken ct = default)
    {
        var outletId = current.OutletId;
        if (cache.TryGetValue(Key(outletId), out LayoutSettingsDto? dto) && dto is not null) return dto;
        var json = await db.OutletSettings.AsNoTracking().Where(s => s.OutletId == outletId).Select(s => s.LayoutJson).FirstOrDefaultAsync(ct);
        dto = Parse(json, log, outletId);
        cache.Set(Key(outletId), dto, TimeSpan.FromMinutes(10));
        return dto;
    }

    /// <summary>Replaces the current outlet's layout (labels trimmed, blank labels and sections become null).</summary>
    public async Task<LayoutSettingsDto> SaveLayoutAsync(SaveLayoutSettingsRequest r, CancellationToken ct)
    {
        var o = await db.Outlets.Include(x => x.Settings).FirstAsync(x => x.OutletId == current.OutletId, ct);
        o.Settings ??= new OutletSettings { OutletId = o.OutletId };
        var layout = Normalize(r);
        o.Settings.LayoutJson = layout.Nav.Count == 0 && layout.Reports.Count == 0 ? null : JsonSerializer.Serialize(layout, Json);
        await db.SaveChangesAsync(ct);
        cache.Remove(Key(o.OutletId));
        return await GetLayoutAsync(ct);
    }

    /// <summary>Trims labels and turns blank labels and sections into null; keeps the order.</summary>
    internal static LayoutSettingsDto Normalize(SaveLayoutSettingsRequest r) => new(
        r.Nav.Select(n => new NavEntryDto(n.Key, Blank(n.Label), n.Hidden, Blank(n.Section))).ToList(),
        r.Reports.Select(x => new ReportEntryDto(x.Key, Blank(x.Label), x.Hidden)).ToList());

    /// <summary>
    /// Reads stored layout JSON. Null, empty or unreadable JSON gives empty lists (logged, never thrown), so a bad row can
    /// never break the sidebar; entries without a key and reports that no longer exist are dropped.
    /// </summary>
    internal static LayoutSettingsDto Parse(string? json, ILogger? log = null, int outletId = 0)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredLayout>(json, Json);
            if (stored is null) return Empty;
            return new LayoutSettingsDto(
                (stored.Nav ?? []).OfType<StoredNav>().Where(n => !string.IsNullOrWhiteSpace(n.Key))
                    .Select(n => new NavEntryDto(n.Key!, Blank(n.Label), n.Hidden, Blank(n.Section))).ToList(),
                (stored.Reports ?? []).OfType<StoredReport>().Where(x => x.Key is not null && ReportKeys.Titles.ContainsKey(x.Key))
                    .Select(x => new ReportEntryDto(x.Key!, Blank(x.Label), x.Hidden)).ToList());
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            (log ?? NullLogger.Instance).LogWarning(ex, "Ignoring unreadable layout settings of outlet {OutletId}", outletId);
            return Empty;
        }
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // tolerant shapes for reading: missing or null members must not throw
    private sealed class StoredLayout
    {
        public List<StoredNav?>? Nav { get; set; }
        public List<StoredReport?>? Reports { get; set; }
    }

    private sealed class StoredNav
    {
        public string? Key { get; set; }
        public string? Label { get; set; }
        public bool Hidden { get; set; }
        public string? Section { get; set; }
    }

    private sealed class StoredReport
    {
        public string? Key { get; set; }
        public string? Label { get; set; }
        public bool Hidden { get; set; }
    }
}
