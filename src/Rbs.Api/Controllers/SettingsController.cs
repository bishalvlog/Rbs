using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "settings")]
public sealed class SettingsController(OutletService outlets, OutletImageService images) : ApiController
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

    /// <summary>Removes the outlet's logo or banner; the app falls back to its default look.</summary>
    [HttpDelete("outlet/{kind}"), HasPermission(Perm.SettingsManage)]
    public async Task<OutletSettingsDto> DeleteImage(OutletImageKind kind, CancellationToken ct)
    {
        await images.DeleteAsync(kind, ct);
        return await outlets.CurrentAsync(ct);
    }
}
