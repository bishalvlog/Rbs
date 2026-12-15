using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Rbs.Application.Common;
using Rbs.Infrastructure.Persistence.Providers;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>
/// Single mode: the one implicit tenant built from configuration. Multi mode: tenants read from the catalog, cached for a
/// minute so a request does not hit the catalog every time.
/// </summary>
public sealed class TenantStore(IOptions<TenancyOptions> options, IConfiguration config, IMemoryCache cache)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);

    public bool IsMulti => options.Value.Mode == TenancyMode.Multi;

    /// <summary>The implicit tenant of Single mode.</summary>
    public Tenant Default => new()
    {
        Code = TenancyOptions.DefaultTenantCode,
        Name = config["Seed:OutletName"] ?? "Default",
        Provider = DatabaseProviders.FromConfig(config),
        ConnectionString = config.GetConnectionString("Rbs") ?? throw new InvalidOperationException("ConnectionStrings:Rbs is missing."),
        Features = options.Value.Features.Count == 0 ? [TenantFeatures.All] : options.Value.Features,
    };

    public const string CodeRule = "2-50 characters: lowercase letters, digits and '-'";
    private static readonly Regex CodePattern = new("^[a-z0-9][a-z0-9-]{1,49}$", RegexOptions.Compiled);

    public static bool IsValidCode(string code) => CodePattern.IsMatch(code);

    // codes that have existed since startup; bounded by the number of real tenants, unlike made-up codes
    private readonly ConcurrentDictionary<string, byte> _known = new();

    /// <summary>True when the code belonged to a real tenant at some point since startup.</summary>
    public bool IsKnown(string code) => !IsMulti || _known.ContainsKey(code.Trim().ToLowerInvariant());

    public async Task<Tenant?> FindAsync(string code, CancellationToken ct = default)
    {
        if (!IsMulti) return string.Equals(code, TenancyOptions.DefaultTenantCode, StringComparison.OrdinalIgnoreCase) ? Default : null;
        code = code.Trim().ToLowerInvariant();
        if (!IsValidCode(code)) return null;
        var key = $"tenant:{code}";
        if (cache.TryGetValue(key, out Tenant? cached)) return cached;
        await using var catalog = CatalogDbContext.Create(config);
        var tenant = await catalog.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code, ct);
        // only real tenants are cached: caching misses would let anyone fill memory with made-up codes
        if (tenant is not null)
        {
            cache.Set(key, tenant, CacheFor);
            _known.TryAdd(code, 0);
        }
        return tenant;
    }

    public async Task<IReadOnlyList<Tenant>> ListActiveAsync(CancellationToken ct = default)
    {
        if (!IsMulti) return [Default];
        await using var catalog = CatalogDbContext.Create(config);
        return await catalog.Tenants.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Code).ToListAsync(ct);
    }
}
