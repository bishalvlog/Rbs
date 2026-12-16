using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "settings")]
public sealed class SettingsController(OutletService outlets, OutletImageService images, LayoutSettingsService layout) : ApiController
{
    /// <summary>Outlet settings; every signed-in user can read them (rates drive the bill preview).</summary>
    [HttpGet("outlet")] public Task<OutletSettingsDto> Get(CancellationToken ct) => outlets.CurrentAsync(ct);

    [HttpPut("outlet"), HasPermission(Perm.SettingsManage)]
    public Task<OutletSettingsDto> Save(SaveOutletSettingsRequest r, CancellationToken ct) => outlets.SaveSettingsAsync(r, ct);

    /// <summary>
    /// Uploads or replaces the outlet's logo (PNG, JPEG or WebP, up to 1 MB) or banner (up to 3 MB): kind is logo or
    /// banner, and the picture goes as multipart/form-data in a field named "file".
    /// </summary>
    [HttpPut("outlet/{kind}"), HasPermission(Perm.SettingsManage)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(OutletImageService.MaxBannerBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = OutletImageService.MaxBannerBytes + 64 * 1024)]
    public async Task<OutletSettingsDto> UploadImage(OutletImageKind kind, IFormFile file, CancellationToken ct)
    {
        await using (var stream = file.OpenReadStream())
            await images.SaveAsync(kind, stream, file.Length, ct);
        return await outlets.CurrentAsync(ct);
    }

    /// <summary>
    /// The outlet's sidebar menu and reports-list layout; every signed-in user can read it (the sidebar needs it).
    /// List order is display order; empty lists (an outlet that never saved one) mean "use the app defaults".
    /// Purely presentational: a hidden entry is only left out of the menu, it never grants or removes a permission.
    /// </summary>
    [HttpGet("layout")] public Task<LayoutSettingsDto> GetLayout(CancellationToken ct) => layout.GetLayoutAsync(ct);

    /// <summary>
    /// Replaces the outlet's sidebar menu and reports-list layout. Menu keys are frontend ids (lowercase letters, digits,
    /// - and _); report keys must be existing reports; keys are unique per list; at most 50 entries per list. Send empty
    /// lists to go back to the app defaults. Purely presentational: hiding an entry never grants or removes a permission.
    /// </summary>
    [HttpPut("layout"), HasPermission(Perm.SettingsManage)]
    public Task<LayoutSettingsDto> SaveLayout(SaveLayoutSettingsRequest r, CancellationToken ct) => layout.SaveLayoutAsync(r, ct);

    /// <summary>Removes the outlet's logo or banner; the app falls back to its default look.</summary>
    [HttpDelete("outlet/{kind}"), HasPermission(Perm.SettingsManage)]
    public async Task<OutletSettingsDto> DeleteImage(OutletImageKind kind, CancellationToken ct)
    {
        await images.DeleteAsync(kind, ct);
        return await outlets.CurrentAsync(ct);
    }
}
