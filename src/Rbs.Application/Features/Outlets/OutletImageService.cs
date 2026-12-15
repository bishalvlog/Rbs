using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Outlets;

public sealed record OutletImageFile(byte[] Content, string ContentType, DateTime UpdatedAt);

/// <summary>
/// Upload, replace and remove the current outlet's logo and banner, and serve them to the web app. Only PNG, JPEG and
/// WebP are accepted, checked by their first bytes rather than the browser's claim; SVG is refused because it can carry script.
/// </summary>
public sealed class OutletImageService(IRbsDbContext db, ICurrentUser current, IClock clock, IMemoryCache cache, ITenantContext tenant)
{
    public const long MaxLogoBytes = 1 * 1024 * 1024;
    public const long MaxBannerBytes = 3 * 1024 * 1024;

    public static long MaxBytes(OutletImageKind kind) => kind == OutletImageKind.Banner ? MaxBannerBytes : MaxLogoBytes;

    /// <summary>Stores <paramref name="content"/> as the current outlet's logo or banner, replacing any earlier one.</summary>
    public async Task SaveAsync(OutletImageKind kind, Stream content, long length, CancellationToken ct)
    {
        if (!Enum.IsDefined(kind)) throw new DomainException("Unknown picture kind.");
        var max = MaxBytes(kind);
        if (length <= 0) throw new DomainException("Choose a picture to upload.");
        if (length > max) throw new DomainException($"The {Name(kind)} must be {max / (1024 * 1024)} MB or smaller.");

        using var buffer = new MemoryStream((int)length);
        await content.CopyToAsync(buffer, ct);
        if (buffer.Length > max) throw new DomainException($"The {Name(kind)} must be {max / (1024 * 1024)} MB or smaller.");
        var bytes = buffer.ToArray();
        var type = Sniff(bytes) ?? throw new DomainException("Upload a PNG, JPEG or WebP picture.");

        var outletId = current.OutletId;
        var image = await db.OutletImages.FirstOrDefaultAsync(i => i.OutletId == outletId && i.Kind == kind, ct);
        if (image is null) db.OutletImages.Add(image = new OutletImage { OutletId = outletId, Kind = kind });
        image.Content = bytes;
        image.ContentType = type;
        image.UpdatedAt = clock.UtcNow;
        image.UpdatedBy = current.UserId;
        Audit.Write(db, current, clock, "Upload", nameof(OutletImage), $"{outletId}:{kind}", newValues: new { kind, type, bytes.Length });
        await db.SaveChangesAsync(ct);
        cache.Remove(OutletService.SettingsKey(tenant.TenantCode, outletId));
    }

    public async Task DeleteAsync(OutletImageKind kind, CancellationToken ct)
    {
        var outletId = current.OutletId;
        var image = await db.OutletImages.FirstOrDefaultAsync(i => i.OutletId == outletId && i.Kind == kind, ct);
        if (image is null) return;
        db.OutletImages.Remove(image);
        Audit.Write(db, current, clock, "Delete", nameof(OutletImage), $"{outletId}:{kind}", oldValues: new { kind, image.ContentType });
        await db.SaveChangesAsync(ct);
        cache.Remove(OutletService.SettingsKey(tenant.TenantCode, outletId));
    }

    /// <summary>The picture of any outlet of this client, for the anonymous image link; null when it has none.</summary>
    public Task<OutletImageFile?> GetAsync(int outletId, OutletImageKind kind, CancellationToken ct) =>
        db.OutletImages.AsNoTracking().Where(i => i.OutletId == outletId && i.Kind == kind)
            .Select(i => new OutletImageFile(i.Content, i.ContentType, i.UpdatedAt)).FirstOrDefaultAsync(ct);

    private static string Name(OutletImageKind kind) => kind == OutletImageKind.Banner ? "banner" : "logo";

    /// <summary>The picture type from its signature bytes, or null when it is not PNG, JPEG or WebP.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
