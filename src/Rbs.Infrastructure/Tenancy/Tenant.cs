using Rbs.Infrastructure.Persistence.Providers;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>A client of the system: one row in the tenant catalog pointing at that client's own database.</summary>
public class Tenant
{
    public int TenantId { get; set; }

    /// <summary>Short, URL-safe id sent in the X-Tenant header and carried in the "tenant" token claim, e.g. "everest-cafe".</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.PostgreSql;
    public string ConnectionString { get; set; } = "";

    /// <summary>Switched-on feature codes (TenantFeatures); "*" switches on all of them.</summary>
    public List<string> Features { get; set; } = [];

    /// <summary>Client-specific settings read with ITenantContext.Setting.</summary>
    public Dictionary<string, string> Settings { get; set; } = [];

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}
