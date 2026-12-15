using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Rbs.Tests.Integration;

/// <summary>
/// Starts PostgreSQL 17 in Docker (Testcontainers) and the real API in memory against it.
/// The database is migrated and seeded with the demo restaurant on startup.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "Password1";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly PostgreSqlContainer sql = new PostgreSqlBuilder("postgres:17").Build();

    /// <summary>Connection string to the application database (the container default points at the postgres database).</summary>
    public string ConnectionString => new NpgsqlConnectionStringBuilder(sql.GetConnectionString()) { Database = "Rbs" }.ConnectionString;

    public async Task InitializeAsync()
    {
        await sql.StartAsync();
        _ = Services; // builds the host: runs migrations and seeding
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await sql.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Rbs", ConnectionString);
        builder.UseSetting("Jwt:Key", "integration-test-signing-key-0123456789abcdef");
        builder.UseSetting("Seed:DemoData", "true");
        builder.UseSetting("Seed:AdminPassword", "Admin123!");
        builder.UseSetting("Seed:DemoPassword", DemoPassword);
        builder.UseSetting("Seed:OutletName", "Thamel");
        builder.UseSetting("RateLimit:LoginPerMinute", "1000");
        builder.UseSetting("Auth:SecureCookies", "false");
        builder.UseSetting("Database:MigrateOnStartup", "true");
    }

    /// <summary>An HTTP client signed in as <paramref name="username"/>.</summary>
    public async Task<HttpClient> SignInAsync(string username, string password = DemoPassword)
    {
        var client = CreateClient();
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return client;
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

internal static class HttpExtensions
{
    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static async Task<JsonElement> PostJsonAsync(this HttpClient c, string url, object? body = null, IDictionary<string, string>? headers = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/" + url) { Content = JsonContent.Create(body ?? new { }, options: ApiFactory.Json) };
        foreach (var (k, v) in headers ?? new Dictionary<string, string>()) req.Headers.Add(k, v);
        return await (await c.SendAsync(req)).ReadJsonAsync();
    }

    public static async Task<HttpResponseMessage> PostRawAsync(this HttpClient c, string url, object? body = null, IDictionary<string, string>? headers = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/" + url) { Content = JsonContent.Create(body ?? new { }, options: ApiFactory.Json) };
        foreach (var (k, v) in headers ?? new Dictionary<string, string>()) req.Headers.Add(k, v);
        return await c.SendAsync(req);
    }

    public static async Task<JsonElement> GetJsonAsync(this HttpClient c, string url) => await (await c.GetAsync("/api/v1/" + url)).ReadJsonAsync();

    public static async Task<JsonElement> PutJsonAsync(this HttpClient c, string url, object body) =>
        await (await c.PutAsync("/api/v1/" + url, JsonContent.Create(body, options: ApiFactory.Json))).ReadJsonAsync();

    public static async Task<HttpResponseMessage> PutRawAsync(this HttpClient c, string url, object body) =>
        await c.PutAsync("/api/v1/" + url, JsonContent.Create(body, options: ApiFactory.Json));

    public static async Task<JsonElement> PatchJsonAsync(this HttpClient c, string url, object body) =>
        await (await c.PatchAsync("/api/v1/" + url, JsonContent.Create(body, options: ApiFactory.Json))).ReadJsonAsync();

    public static async Task<HttpResponseMessage> PatchRawAsync(this HttpClient c, string url, object body) =>
        await c.PatchAsync("/api/v1/" + url, JsonContent.Create(body, options: ApiFactory.Json));

    public static async Task<HttpResponseMessage> DeleteRawAsync(this HttpClient c, string url, object? body = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/" + url);
        if (body is not null) req.Content = JsonContent.Create(body, options: ApiFactory.Json);
        return await c.SendAsync(req);
    }

    /// <summary>Asserts a failed call and returns its Problem Details body.</summary>
    public static async Task<JsonElement> ProblemAsync(this Task<HttpResponseMessage> call, System.Net.HttpStatusCode status)
    {
        var res = await call;
        res.StatusCode.Should().Be(status, await res.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    public static int Int(this JsonElement e, string name) => e.GetProperty(name).GetInt32();
    public static decimal Dec(this JsonElement e, string name) => e.GetProperty(name).GetDecimal();
    public static string Str(this JsonElement e, string name) => e.GetProperty(name).GetString()!;
}
