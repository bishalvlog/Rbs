using Microsoft.AspNetCore.DataProtection;
using Rbs.Application.Abstractions;

namespace Rbs.Api.Infrastructure;

/// <summary>
/// Signed links (valid 30 days) to a bill PDF for the SMS channel (FR-BIL-08). The link names the tenant (?tenant=) so
/// the right database is opened, and the signed token carries it too so a link cannot be replayed against another client.
/// </summary>
public sealed class BillLinkService(IDataProtectionProvider provider, IConfiguration config, ITenantContext tenant) : IBillLinkService
{
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("rbs.bill-link").ToTimeLimitedDataProtector();

    public string CreateLink(int billId)
    {
        var token = _protector.Protect($"{tenant.TenantCode}:{billId}", TimeSpan.FromDays(30));
        var baseUrl = (config["Rbs:PublicBaseUrl"] ?? "").TrimEnd('/');
        return $"{baseUrl}/api/v1/public/bills/{Uri.EscapeDataString(token)}?tenant={Uri.EscapeDataString(tenant.TenantCode)}";
    }

    public int? ReadToken(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token).Split(':', 2);
            return parts.Length == 2 && parts[0] == tenant.TenantCode ? int.Parse(parts[1]) : null;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}
