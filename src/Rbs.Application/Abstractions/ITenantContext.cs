namespace Rbs.Application.Abstractions;

/// <summary>
/// The client (tenant) the current request or background job works for. Every tenant has its own database, so the use
/// cases never filter by tenant; they only ask which optional features and settings this client has.
/// </summary>
public interface ITenantContext
{
    string TenantCode { get; }
    string TenantName { get; }

    /// <summary>Feature codes from <see cref="Common.TenantFeatures"/> that are switched on for this client.</summary>
    IReadOnlyList<string> Features { get; }

    bool HasFeature(string feature);

    /// <summary>A client-specific setting from the tenant catalog, or null when the client does not override it.</summary>
    string? Setting(string key);
}
