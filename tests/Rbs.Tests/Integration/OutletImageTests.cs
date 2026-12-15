using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Rbs.Tests.Integration;

/// <summary>Outlet logo and banner: upload, anonymous image link, replace, type and size checks, permission, removal.</summary>
[Collection(ApiCollection.Name)]
public class OutletImageTests(ApiFactory api)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46];

    private static Task<HttpResponseMessage> UploadAsync(HttpClient c, string kind, byte[] content, string type = "image/png")
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        var form = new MultipartFormDataContent { { file, "file", "picture" } };
        return c.PutAsync($"/api/v1/settings/outlet/{kind}", form);
    }

    [Fact]
    public async Task Admin_uploads_replaces_and_removes_the_logo_and_anyone_can_load_it()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        await admin.DeleteRawAsync("settings/outlet/logo");
        (await admin.GetJsonAsync("settings/outlet")).GetProperty("logoUrl").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        var res = await UploadAsync(admin, "logo", Png);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var url = (await res.ReadJsonAsync()).Str("logoUrl");
        url.Should().StartWith("/api/v1/public/outlets/").And.Contain("/logo?");
        (await admin.GetJsonAsync("settings/outlet")).Str("logoUrl").Should().Be(url, "the cached settings are refreshed");

        var anonymous = api.CreateClient();
        var img = await anonymous.GetAsync(url);
        img.StatusCode.Should().Be(HttpStatusCode.OK);
        img.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await img.Content.ReadAsByteArrayAsync()).Should().Equal(Png);

        await Task.Delay(20);
        var replaced = (await (await UploadAsync(admin, "logo", Jpeg, "image/jpeg")).ReadJsonAsync()).Str("logoUrl");
        replaced.Should().NotBe(url, "a new picture gets a new link so browsers do not show the cached one");
        (await anonymous.GetAsync(replaced)).Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");

        var removed = await (await admin.DeleteRawAsync("settings/outlet/logo")).ReadJsonAsync();
        removed.GetProperty("logoUrl").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await anonymous.GetAsync(replaced)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Banner_is_separate_from_the_logo()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        var s = await (await UploadAsync(admin, "banner", Png)).ReadJsonAsync();
        s.Str("bannerUrl").Should().Contain("/banner?");
        await admin.DeleteRawAsync("settings/outlet/banner");
    }

    [Fact]
    public async Task Svg_html_and_oversized_files_are_refused()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        (await UploadAsync(admin, "logo", Encoding.UTF8.GetBytes("<svg><script>alert(1)</script></svg>"), "image/png"))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var big = new byte[1024 * 1024 + 1];
        Png.CopyTo(big, 0);
        (await UploadAsync(admin, "logo", big)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "logos are 1 MB at most");
        (await UploadAsync(admin, "poster", Png)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Staff_without_settings_permission_cannot_upload()
    {
        var store = await api.SignInAsync("store");
        (await UploadAsync(store, "logo", Png)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
