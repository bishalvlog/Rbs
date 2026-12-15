using System.Text;
using Rbs.Application.Features.Outlets;

namespace Rbs.Tests.Unit;

public class OutletImageSniffTests
{
    [Fact]
    public void Png_jpeg_and_webp_are_recognised_by_their_first_bytes()
    {
        OutletImageService.Sniff([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]).Should().Be("image/png");
        OutletImageService.Sniff([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]).Should().Be("image/jpeg");
        OutletImageService.Sniff(Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPVP8 ")).Should().Be("image/webp");
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("GIF89a")]
    [InlineData("<html>")]
    [InlineData("")]
    public void Anything_else_is_refused(string content) =>
        OutletImageService.Sniff(Encoding.ASCII.GetBytes(content)).Should().BeNull();
}
