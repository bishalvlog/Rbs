namespace Rbs.Infrastructure.Tenancy;

public enum TenancyMode
{
    /// <summary>One implicit tenant ("default") on ConnectionStrings:Rbs. No catalog, no X-Tenant header.</summary>
    Single,

    /// <summary>Tenants come from the catalog database (ConnectionStrings:Catalog); each one has its own database.</summary>
    Multi,
}

public sealed class TenancyOptions
{
    public const string Section = "Tenancy";
    public const string DefaultTenantCode = "default";

    public TenancyMode Mode { get; set; } = TenancyMode.Single;

    /// <summary>Header that names the tenant on anonymous requests (login, refresh). Signed-in requests use the token claim.</summary>
    public string Header { get; set; } = "X-Tenant";

    /// <summary>Single mode: features of the implicit tenant. Empty switches on all of them.</summary>
    public List<string> Features { get; set; } = [];

    /// <summary>Multi mode: tenants created or updated in the catalog on startup, matched by Code.</summary>
    public List<Tenant> Tenants { get; set; } = [];
}
