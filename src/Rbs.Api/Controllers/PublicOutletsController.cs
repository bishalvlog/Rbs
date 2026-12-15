using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

/// <summary>
/// Outlet logos and banners for img tags: no sign-in (the sign-in page shows them too); the client comes from ?tenant=.
/// Links from the settings carry ?v=, so a new upload gets a new link and browsers may cache each one for a week;
/// links without it are revalidated on every load.
/// </summary>
[Route(Base + "public/outlets")]
[AllowAnonymous]
public sealed class PublicOutletsController(OutletImageService images) : ApiController
{
    [HttpGet("{outletId:int}/{kind}")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "image/png", "image/jpeg", "image/webp")]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Image(int outletId, OutletImageKind kind, CancellationToken ct)
    {
        var image = await images.GetAsync(outletId, kind, ct);
        if (image is null) return NotFound();
        // a versioned link never changes; an unversioned one (sign-in page, before settings are known) must revalidate
        Response.Headers[HeaderNames.CacheControl] = Request.Query.ContainsKey("v") ? "public, max-age=604800, immutable" : "no-cache";
        Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        var etag = new EntityTagHeaderValue($"\"{image.UpdatedAt.Ticks:x}\"");
        return File(image.Content, image.ContentType, lastModified: DateTime.SpecifyKind(image.UpdatedAt, DateTimeKind.Utc), entityTag: etag);
    }
}
