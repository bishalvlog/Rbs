using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Rbs.Tests.Integration;

/// <summary>Error log end to end (docs/specs/error-logging.md): capture, masking, one row per failure, admin screen, trigger, clean-up.</summary>
[Collection(ApiCollection.Name)]
public class ErrorLogTests(ApiFactory api)
{
    private async Task<JsonElement?> RowAsync(string reference)
    {
        await using var db = new NpgsqlConnection(api.ConnectionString);
        await db.OpenAsync();
        for (var i = 0; i < 50; i++)
        {
            await using var cmd = new NpgsqlCommand("""SELECT row_to_json(e)::text FROM "ErrorLogs" e WHERE "ReferenceId" = @r""", db);
            cmd.Parameters.AddWithValue("r", reference);
            if (await cmd.ExecuteScalarAsync() is string json) return JsonDocument.Parse(json).RootElement.Clone();
            await Task.Delay(100); // rows are written in the background
        }
        return null;
    }

    private async Task<string?> SqlErrorAsync(string sql)
    {
        await using var db = new NpgsqlConnection(api.ConnectionString);
        await db.OpenAsync();
        try
        {
            await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.MessageText;
        }
    }

    [Fact]
    public async Task Failed_sign_in_is_saved_once_with_the_password_masked()
    {
        var client = api.CreateClient();
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "hari.cashier", password = "Wr0ng-Secret!" });
        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var reference = body.GetProperty("referenceId").GetString()!;
        reference.Should().MatchRegex("^ERR-[2-9A-HJKMNP-Z]{6}$");

        var row = (await RowAsync(reference)).Should().NotBeNull().And.Subject.As<JsonElement?>()!.Value;
        row.GetProperty("StatusCode").GetInt32().Should().Be(401);
        row.GetProperty("Module").GetString().Should().Be("Auth");
        row.GetProperty("RequestBody").GetString().Should().Contain("\"password\":\"***\"");
        row.ToString().Should().NotContain("Wr0ng-Secret!");
    }

    [Fact]
    public async Task Web_app_report_of_a_saved_call_is_merged_and_limits_are_enforced()
    {
        var anon = api.CreateClient();
        var crash = await anon.PostAsJsonAsync("/api/v1/client-errors", new { kind = "PageCrash", message = "boom", pageUrl = "/bills/1?pin=1234" });
        crash.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var reference = (await crash.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("referenceId").GetString()!;
        var row = (await RowAsync(reference))!.Value;
        row.GetProperty("Source").GetInt32().Should().Be(2);
        row.GetProperty("PageUrl").GetString().Should().Be("/bills/1?pin=***");

        (await anon.PostAsJsonAsync("/api/v1/client-errors", new { kind = "Script", message = new string('x', 17_000) })).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await anon.PostAsJsonAsync("/api/v1/client-errors", new { message = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Admin_resolves_an_error_and_the_trigger_protects_the_details()
    {
        var manager = await api.SignInAsync("sita.manager");
        var denied = await manager.GetAsync("/api/v1/error-logs");
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var reference = (await denied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("referenceId").GetString()!;
        var id = (await RowAsync(reference))!.Value.GetProperty("ErrorLogId").GetInt64();

        var admin = await api.SignInAsync("admin", "Admin123!");
        (await admin.PatchAsJsonAsync($"/api/v1/error-logs/{id}/status", new { status = "Resolved" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var resolved = await (await admin.PatchAsJsonAsync($"/api/v1/error-logs/{id}/status", new { status = "Resolved", resolutionNote = "Expected" })).ReadJsonAsync();
        resolved.GetProperty("status").GetString().Should().Be("Resolved");
        resolved.GetProperty("resolvedBy").ValueKind.Should().Be(JsonValueKind.Number);

        (await SqlErrorAsync($"""UPDATE "ErrorLogs" SET "ErrorMessage" = 'edited' WHERE "ErrorLogId" = {id}""")).Should().Contain("cannot be changed");
        (await SqlErrorAsync($"""DELETE FROM "ErrorLogs" WHERE "ErrorLogId" = {id}""")).Should().Contain("younger than 3 months");
        (await SqlErrorAsync($"""UPDATE "ErrorLogs" SET "Status" = 2 WHERE "ErrorLogId" = {id}""")).Should().BeNull();
    }

    [Fact]
    public async Task Clean_up_deletes_only_rows_older_than_three_months()
    {
        await using (var db = new NpgsqlConnection(api.ConnectionString))
        {
            await db.OpenAsync();
            await new NpgsqlCommand("""
                INSERT INTO "ErrorLogs" ("ReferenceId","ErrorType","Severity","Source","ErrorMessage","Environment","CreatedAt","Status") VALUES
                ('ERR-33333A',1,3,1,'old','Testing',(now() AT TIME ZONE 'UTC') - interval '3 months 1 day',1),
                ('ERR-33333B',1,3,1,'young','Testing',(now() AT TIME ZONE 'UTC') - interval '3 months' + interval '1 day',1)
                """, db).ExecuteNonQueryAsync();
        }
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Rbs.Infrastructure.ErrorLogging.ErrorLogCleanupJob>().RunAsync(CancellationToken.None);

        (await RowAsync("ERR-33333A")).Should().BeNull();
        (await RowAsync("ERR-33333B")).Should().NotBeNull();
    }
}
