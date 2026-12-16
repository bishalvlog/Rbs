using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Rbs.Tests.Integration;

/// <summary>Per-outlet sidebar menu and reports-list layout: defaults, save and read back, validation, permission, bad stored JSON.</summary>
[Collection(ApiCollection.Name)]
public class LayoutSettingsApiTests(ApiFactory api)
{
    private static readonly object Defaults = new { nav = Array.Empty<object>(), reports = Array.Empty<object>() };

    [Fact]
    public async Task Layout_starts_empty_saves_in_order_and_is_readable_by_any_signed_in_user()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        await admin.PutJsonAsync("settings/layout", Defaults);
        var empty = await admin.GetJsonAsync("settings/layout");
        empty.GetProperty("nav").GetArrayLength().Should().Be(0);
        empty.GetProperty("reports").GetArrayLength().Should().Be(0);

        var saved = await admin.PutJsonAsync("settings/layout", new
        {
            nav = new object[]
            {
                new { key = "tables", label = "  Floor  ", hidden = false, section = "Service" },
                new { key = "dashboard", label = " ", hidden = true, section = (string?)null },
            },
            reports = new object[]
            {
                new { key = "wastage", label = (string?)null, hidden = true },
                new { key = "daily-sales", label = "Sales", hidden = false },
            },
        });
        var nav = saved.GetProperty("nav");
        nav.GetArrayLength().Should().Be(2);
        nav[0].Str("key").Should().Be("tables");
        nav[0].Str("label").Should().Be("Floor", "labels are trimmed");
        nav[0].Str("section").Should().Be("Service");
        nav[1].Str("key").Should().Be("dashboard");
        nav[1].GetProperty("label").ValueKind.Should().Be(JsonValueKind.Null, "a blank label means the default caption");
        nav[1].GetProperty("hidden").GetBoolean().Should().BeTrue();
        saved.GetProperty("reports")[0].Str("key").Should().Be("wastage");

        // another user (no settings permission) reads the same layout, freshly cached after the save
        var kitchen = await api.SignInAsync("kitchen");
        var read = await kitchen.GetJsonAsync("settings/layout");
        read.GetRawText().Should().Be(saved.GetRawText());

        await admin.PutJsonAsync("settings/layout", Defaults);
        (await kitchen.GetJsonAsync("settings/layout")).GetProperty("nav").GetArrayLength().Should().Be(0, "empty lists restore the defaults");
    }

    [Fact]
    public async Task Invalid_layouts_are_refused()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        await admin.PutRawAsync("settings/layout", new { nav = new[] { new { key = "Bad Key", hidden = false } }, reports = Array.Empty<object>() })
            .ProblemAsync(HttpStatusCode.BadRequest);
        await admin.PutRawAsync("settings/layout", new { nav = Array.Empty<object>(), reports = new[] { new { key = "no-such-report", hidden = false } } })
            .ProblemAsync(HttpStatusCode.BadRequest);
        await admin.PutRawAsync("settings/layout", new { nav = new[] { new { key = "tables", hidden = false, section = "Kitchen" } }, reports = Array.Empty<object>() })
            .ProblemAsync(HttpStatusCode.BadRequest);
        await admin.PutRawAsync("settings/layout", new
        {
            nav = new[] { new { key = "tables", hidden = false }, new { key = "tables", hidden = true } },
            reports = Array.Empty<object>(),
        }).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Staff_without_settings_permission_cannot_save()
    {
        var store = await api.SignInAsync("store");
        await store.PutRawAsync("settings/layout", Defaults).ProblemAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Corrupted_stored_json_reads_as_defaults()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        await admin.PutJsonAsync("settings/layout", new { nav = new[] { new { key = "tables", hidden = false } }, reports = Array.Empty<object>() });
        var outletId = (await admin.GetJsonAsync("settings/outlet")).Int("outletId");

        await using (var conn = new NpgsqlConnection(api.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE \"OutletSettings\" SET \"LayoutJson\" = '{broken' WHERE \"OutletId\" = @id", conn);
            cmd.Parameters.AddWithValue("id", outletId);
            (await cmd.ExecuteNonQueryAsync()).Should().Be(1);
        }
        ((MemoryCache)api.Services.GetRequiredService<IMemoryCache>()).Clear();

        var read = await admin.GetJsonAsync("settings/layout");
        read.GetProperty("nav").GetArrayLength().Should().Be(0);
        read.GetProperty("reports").GetArrayLength().Should().Be(0);

        await admin.PutJsonAsync("settings/layout", Defaults); // saving repairs the row
    }
}
