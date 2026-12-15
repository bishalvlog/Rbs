using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Settings;

namespace Rbs.Api.Controllers;

/// <summary>
/// System settings: global values (admin only) with per-outlet overrides where a setting allows them. Each entry shows the
/// default, the global value, this outlet's override and the value in effect here.
/// </summary>
[Route(Base + "system-settings")]
[HasPermission(Perm.SettingsManage)]
public sealed class SystemSettingsController(SystemSettingService settings) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<SystemSettingDto>> List(CancellationToken ct) => settings.ListAsync(ct);

    /// <summary>forOutlet=false sets the global value (admins only); true sets this outlet's override.</summary>
    [HttpPut("{key}")]
    public Task<SystemSettingDto> Set(string key, SaveSystemSettingRequest r, CancellationToken ct) => settings.SetAsync(key, r, ct);

    /// <summary>Removes this outlet's override so the global value applies again.</summary>
    [HttpDelete("{key}/outlet")]
    public Task<SystemSettingDto> ClearOutlet(string key, CancellationToken ct) => settings.ClearOutletOverrideAsync(key, ct);
}
