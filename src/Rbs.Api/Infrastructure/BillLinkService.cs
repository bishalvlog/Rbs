using Microsoft.AspNetCore.DataProtection;
using Rbs.Application.Abstractions;

namespace Rbs.Api.Infrastructure;

/// <summary>Signed links (valid 30 days) to a bill PDF for the SMS channel (FR-BIL-08).</summary>
public sealed class BillLinkService(IDataProtectionProvider provider, IConfiguration config) : IBillLinkService
{
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("rbs.bill-link").ToTimeLimitedDataProtector();

    public string CreateLink(int billId)
    {
        var token = _protector.Protect(billId.ToString(), TimeSpan.FromDays(30));
        var baseUrl = (config["Rbs:PublicBaseUrl"] ?? "").TrimEnd('/');
        return $"{baseUrl}/api/v1/public/bills/{Uri.EscapeDataString(token)}";
    }

    public int? ReadToken(string token)
    {
        try { return int.Parse(_protector.Unprotect(token)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}
