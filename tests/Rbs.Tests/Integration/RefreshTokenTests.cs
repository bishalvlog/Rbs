using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Rbs.Tests.Integration;

/// <summary>Refresh-token rotation: concurrent refreshes from two tabs must not sign the user out; real reuse still must.</summary>
[Collection(ApiCollection.Name)]
public class RefreshTokenTests(ApiFactory api)
{
    private HttpClient Client() => api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static string RefreshCookie(HttpResponseMessage res) =>
        res.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).First(c => c.StartsWith("rbs_refresh="));

    private async Task<HttpResponseMessage> RefreshAsync(string cookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        req.Headers.Add("Cookie", cookie);
        return await Client().SendAsync(req);
    }

    [Fact]
    public async Task Two_tabs_refreshing_with_the_same_cookie_both_stay_signed_in()
    {
        var login = await Client().PostAsJsonAsync("/api/v1/auth/login", new { username = "admin", password = "Admin123!" });
        login.EnsureSuccessStatusCode();
        var shared = RefreshCookie(login);

        var tabA = await RefreshAsync(shared);
        var tabB = await RefreshAsync(shared); // the old cookie, moments after tab A rotated it
        tabA.StatusCode.Should().Be(HttpStatusCode.OK);
        tabB.StatusCode.Should().Be(HttpStatusCode.OK, "a refresh racing another tab is not token theft");

        (await RefreshAsync(RefreshCookie(tabA))).StatusCode.Should().Be(HttpStatusCode.OK, "tab A's session survives");
    }

    [Fact]
    public async Task Reusing_a_token_after_signing_out_is_refused()
    {
        var login = await Client().PostAsJsonAsync("/api/v1/auth/login", new { username = "admin", password = "Admin123!" });
        var cookie = RefreshCookie(login);
        using (var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout"))
        {
            logout.Headers.Add("Cookie", cookie);
            (await Client().SendAsync(logout)).EnsureSuccessStatusCode();
        }
        (await RefreshAsync(cookie)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_without_a_cookie_is_a_plain_401_problem()
    {
        var res = await Client().PostAsync("/api/v1/auth/refresh", null);
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await res.Content.ReadAsStringAsync()).Should().Contain("Session expired");
    }
}
