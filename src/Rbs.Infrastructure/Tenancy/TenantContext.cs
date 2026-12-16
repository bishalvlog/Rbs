using Rbs.Application.Abstractions;
using Rbs.Application.Common;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>Thrown when tenant data is needed but the request did not say which client it is for.</summary>
public sealed class TenantNotResolvedException()
    : Exception("No client was selected. Send the X-Tenant header (or ?tenant=) with the client code.");

/// <summary>
/// The tenant of the current scope. TenantMiddleware sets it per request and TenantScopes per background job;
/// in Single mode it falls back to the implicit tenant.
/// </summary>
public sealed class TenantContext(TenantStore store) : ITenantContext
{
    private Tenant? _tenant;

    public Tenant Tenant => _tenant ??= store.IsMulti ? throw new TenantNotResolvedException() : store.Default;

    /// <summary>The tenant when it is known, without throwing (error logging of requests that failed before it was picked).</summary>
    public Tenant? Current => _tenant ?? (store.IsMulti ? null : Tenant);

    public void Set(Tenant tenant)
    {
        if (_tenant is not null && _tenant.Code != tenant.Code)
            throw new InvalidOperationException($"This scope already works for tenant '{_tenant.Code}'.");
        _tenant = tenant;
    }

    public string TenantCode => Tenant.Code;
    public string TenantName => Tenant.Name;

    public IReadOnlyList<string> Features => Tenant.Features.Contains(TenantFeatures.All)
        ? TenantFeatures.Known
        : TenantFeatures.Known.Where(f => Tenant.Features.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();

    public bool HasFeature(string feature) =>
        Tenant.Features.Contains(TenantFeatures.All) || Tenant.Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    public string? Setting(string key) => Tenant.Settings.GetValueOrDefault(key);
}
