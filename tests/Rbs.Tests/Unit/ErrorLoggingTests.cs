using Microsoft.Extensions.Configuration;
using Npgsql;
using Rbs.Api.Controllers;
using Rbs.Application.Common;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Application.Features.ErrorLogs;
using Rbs.Domain.Common;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.ErrorLogging;

namespace Rbs.Tests.Unit;

/// <summary>Secret masking (AC13, E11), references (AC22), classification (AC1–AC4) and retention (AC28, AC31) of the error log.</summary>
public class ErrorLoggingTests
{
    private const string Jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIiwibmFtZSI6ImFkbWluIn0.c2lnbmF0dXJlLXZhbHVlLWhlcmU";
    private static readonly SecretMasker Masker = new(["SuperSecretSigningKey-0123456789", "Host=db;Password=Pg$ecret99"]);

    [Theory]
    [InlineData("{\"username\":\"hari\",\"password\":\"Hunter2!\"}", "Hunter2!")]
    [InlineData("{\"currentPassword\":\"old-pass-1\",\"newPassword\":\"new-pass-2\"}", "old-pass-1")]
    [InlineData("{\"pin\":\"4321\"}", "4321")]
    [InlineData("{\"newPin\":\"9876\"}", "9876")]
    [InlineData("{\"otp\":\"552211\"}", "552211")]
    [InlineData("{\"refreshToken\":\"r3fr3sh-t0ken\"}", "r3fr3sh-t0ken")]
    [InlineData("{\"apiKey\":\"key-abc-123\"}", "key-abc-123")]
    [InlineData("{\"settings\":{\"smsToken\":\"gw-token-77\"}}", "gw-token-77")]
    [InlineData("{\"cardNumber\":\"4111111111111111\"}", "4111111111111111")]
    [InlineData("{\"items\":[{\"note\":\"pay with 4111 1111 1111 1111\"}]}", "4111 1111 1111 1111")]
    public void Json_bodies_lose_every_secret(string body, string secret)
    {
        var masked = Masker.MaskJson(body)!;
        masked.Should().NotContain(secret).And.Contain(SecretMasker.Mask);
    }

    [Fact]
    public void Ordinary_json_fields_are_kept()
    {
        var masked = Masker.MaskJson("{\"username\":\"hari.cashier\",\"tableId\":4,\"shipping\":\"yes\",\"mapping\":\"a\"}")!;
        masked.Should().Contain("hari.cashier").And.Contain("\"tableId\":4").And.Contain("\"shipping\":\"yes\"").And.Contain("\"mapping\":\"a\"");
    }

    [Theory]
    [InlineData("Failed to connect: Host=db;Password=Pg$ecret99", "Pg$ecret99")]
    [InlineData("Server=sql;User Id=sa;Password=Sa-Pass-2026;", "Sa-Pass-2026")]
    [InlineData("Authorization: Bearer abc.def-ghi_jkl", "abc.def-ghi_jkl")]
    [InlineData("token " + Jwt, Jwt)]
    [InlineData("signing key SuperSecretSigningKey-0123456789 rejected", "SuperSecretSigningKey-0123456789")]
    [InlineData("smtp password='M@ilPass1' refused", "M@ilPass1")]
    [InlineData("card 5500 0000 0000 0004 declined", "5500 0000 0000 0004")]
    [InlineData("otp: 123456", "123456")]
    public void Secrets_inside_messages_and_stack_traces_are_masked(string text, string secret) =>
        Masker.MaskText(text).Should().NotContain(secret).And.Contain(SecretMasker.Mask);

    [Fact]
    public void Numbers_that_are_not_cards_are_kept() =>
        Masker.MaskText("invoice INV-2026-000123 total 1234567890123 at table 12").Should().Contain("1234567890123");

    [Fact]
    public void Query_strings_mask_by_key_and_keep_the_rest()
    {
        var masked = Masker.MaskQuery("?from=2026-12-01&access_token=abc123&tenant=thamel&pin=1234")!;
        masked.Should().Be("from=2026-12-01&access_token=***&tenant=thamel&pin=***");
    }

    [Fact]
    public void Personal_data_is_masked_only_when_switched_on()
    {
        const string body = "{\"fullName\":\"Anil Shrestha\",\"phone\":\"9841000000\"}";
        new SecretMasker([]).MaskJson(body).Should().Contain("Anil Shrestha");
        new SecretMasker([], maskPersonalData: true).MaskJson(body).Should().NotContain("Anil Shrestha").And.NotContain("9841000000");
    }

    [Fact]
    public void Body_that_is_not_json_is_masked_as_text() =>
        Masker.MaskJson("{\"password\":\"Hunter2!\",\"cut").Should().NotContain("Hunter2!");

    [Fact]
    public void Sanitize_cuts_every_column_to_its_length()
    {
        var e = Masker.Sanitize(new ErrorEntry { ErrorMessage = "x", UserMessage = new string('u', 900), Endpoint = new string('e', 400), RequestBody = "{\"a\":\"" + new string('b', 9000) + "\"}" });
        e.UserMessage!.Length.Should().Be(500);
        e.UserMessage.Should().EndWith(SecretMasker.Truncated);
        e.Endpoint!.Length.Should().Be(300);
        e.RequestBody!.Length.Should().Be(4096);
    }

    [Fact]
    public void Configured_secrets_are_collected_from_settings()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Rbs"] = "Host=localhost;Database=Rbs;Username=postgres;Password=Very$ecret1",
            ["Jwt:Key"] = "jwt-signing-key-0123456789abcdef",
            ["Sms:Token"] = "sms-gateway-token-1",
            ["Jwt:AccessTokenMinutes"] = "15",
            ["Auth:SecureCookies"] = "true",
            ["Seed:OutletName"] = "Thamel",
        }).Build();
        var secrets = ErrorRecorder.ConfiguredSecrets(config).ToList();
        secrets.Should().Contain(["Very$ecret1", "jwt-signing-key-0123456789abcdef", "sms-gateway-token-1"]);
        secrets.Should().NotContain(["15", "true", "Thamel"]);
    }

    [Fact]
    public void References_are_short_and_have_no_look_alike_characters()
    {
        var refs = Enumerable.Range(0, 2000).Select(_ => ErrorReference.New()).ToList();
        refs.Should().OnlyContain(r => ErrorReference.IsValid(r) && r.Length == 10 && r.StartsWith("ERR-"));
        refs.SelectMany(r => r[4..]).Should().NotContain(['0', 'O', '1', 'I', 'L']);
        refs.Distinct().Count().Should().BeGreaterThan(1990);
        ErrorReference.IsValid("ERR-0OO1IL").Should().BeFalse();
    }

    public static TheoryData<Exception, ErrorType, ErrorSeverity, string?> Exceptions => new()
    {
        { new FluentValidation.ValidationException("bad"), ErrorType.User, ErrorSeverity.Info, "VALIDATION" },
        { new NotFoundException("Bill", 4), ErrorType.User, ErrorSeverity.Info, "NOT_FOUND" },
        { new ConflictException("taken"), ErrorType.User, ErrorSeverity.Info, "CONFLICT" },
        { new ForbiddenException("no", Perm.BillVoid), ErrorType.User, ErrorSeverity.Warning, "FORBIDDEN" },
        { new AuthenticationFailedException("wrong"), ErrorType.User, ErrorSeverity.Warning, "SIGN_IN_FAILED" },
        { new DomainException("no shift", "shift.closed"), ErrorType.User, ErrorSeverity.Info, "shift.closed" },
        { new DomainException("rule"), ErrorType.User, ErrorSeverity.Info, "BUSINESS_RULE" },
        { new InvalidOperationException("boom"), ErrorType.Api, ErrorSeverity.Error, null },
        { new Microsoft.EntityFrameworkCore.DbUpdateException("save", new PostgresException("dup", "ERROR", "ERROR", "23505")), ErrorType.Database, ErrorSeverity.Error, "23505" },
        { new PostgresException("auth", "FATAL", "FATAL", "28P01"), ErrorType.Database, ErrorSeverity.Critical, "28P01" },
        { new PostgresException("gone", "FATAL", "FATAL", "08006"), ErrorType.Database, ErrorSeverity.Critical, "08006" },
        { new NpgsqlException("Failed to connect", new System.Net.Sockets.SocketException()), ErrorType.Database, ErrorSeverity.Critical, "CONNECTION" },
        { new NpgsqlException("Timeout", new TimeoutException()), ErrorType.Database, ErrorSeverity.Error, "TIMEOUT" },
        { new HttpRequestException("gateway down"), ErrorType.External, ErrorSeverity.Error, "EXTERNAL" },
    };

    [Theory, MemberData(nameof(Exceptions))]
    public void Exceptions_get_their_type_severity_and_code(Exception ex, ErrorType type, ErrorSeverity severity, string? code)
    {
        var kind = ErrorClassifier.Classify(ex);
        kind.Type.Should().Be(type);
        kind.Severity.Should().Be(severity);
        kind.Code.Should().Be(code);
    }

    [Theory]
    [InlineData(400, ErrorType.User, ErrorSeverity.Info)]
    [InlineData(403, ErrorType.User, ErrorSeverity.Warning)]
    [InlineData(404, ErrorType.User, ErrorSeverity.Info)]
    [InlineData(422, ErrorType.User, ErrorSeverity.Info)]
    [InlineData(423, ErrorType.User, ErrorSeverity.Warning)]
    [InlineData(429, ErrorType.User, ErrorSeverity.Warning)]
    [InlineData(500, ErrorType.Api, ErrorSeverity.Error)]
    [InlineData(503, ErrorType.Api, ErrorSeverity.Critical)]
    public void Responses_without_an_exception_are_classified_by_status(int status, ErrorType type, ErrorSeverity severity)
    {
        var kind = ErrorClassifier.FromStatus(status);
        kind.Type.Should().Be(type);
        kind.Severity.Should().Be(severity);
    }

    [Fact]
    public void The_failing_class_and_method_are_the_apps_own_code()
    {
        Exception caught;
        try { Thrower.FailAsync().GetAwaiter().GetResult(); throw new InvalidOperationException("not reached"); }
        catch (Exception ex) { caught = ex; }
        ErrorClassifier.AppFrame(caught).Should().Be((nameof(Thrower), nameof(Thrower.FailAsync)));
    }

    [Fact]
    public void A_marked_exception_is_found_through_its_wrappers()
    {
        var inner = new InvalidOperationException("inner");
        var outer = new AggregateException(new Exception("wrap", inner));
        ErrorCapture.Find(outer).Should().BeNull();
        ErrorCapture.Mark(inner, "ERR-ABCDEF");
        ErrorCapture.Find(outer).Should().Be("ERR-ABCDEF");
        ErrorCapture.Related(outer, inner).Should().BeTrue();
        ErrorCapture.Related(outer, new Exception("other")).Should().BeFalse();
    }

    [Fact]
    public void Same_fault_gives_the_same_fingerprint()
    {
        var a = new ErrorEntry { ErrorType = ErrorType.Api, ExceptionType = "System.NullReferenceException", Endpoint = "api/v1/reports/{key}", ClassName = "ReportService", MethodName = "SalesAsync" };
        (a with { ErrorMessage = "other text", ReferenceId = "ERR-XXXXXX" }).Fingerprint().Should().Be(a.Fingerprint());
        (a with { Endpoint = "api/v1/bills/{id}" }).Fingerprint().Should().NotBe(a.Fingerprint());
    }

    [Theory]
    [InlineData(3, "2026-09-16")]
    [InlineData(6, "2026-06-16")]
    [InlineData(1, "2026-09-16")]  // never below 3 months
    [InlineData(0, "2026-09-16")]
    public void Retention_cutoff_never_goes_below_three_months(int months, string expected) =>
        ErrorLogCleanupJob.CutoffFor(new DateTime(2026, 12, 16), months).Should().Be(DateTime.Parse(expected));

    [Theory]
    [InlineData(ErrorStatus.Resolved, null, false)]
    [InlineData(ErrorStatus.Ignored, " ", false)]
    [InlineData(ErrorStatus.Resolved, "Fixed in 1.0.1", true)]
    [InlineData(ErrorStatus.InProgress, null, true)]
    [InlineData(ErrorStatus.New, null, true)]
    [InlineData((ErrorStatus)9, null, false)]
    public void Closing_an_error_needs_a_note(ErrorStatus status, string? note, bool valid) =>
        new ErrorStatusRequestValidator().Validate(new ErrorStatusRequest(status, note)).IsValid.Should().Be(valid);

    [Fact]
    public void Long_notes_are_refused() =>
        new ErrorStatusRequestValidator().Validate(new ErrorStatusRequest(ErrorStatus.Resolved, new string('n', 1001))).IsValid.Should().BeFalse();

    [Theory]
    [InlineData("api/v1/audit-logs/3", "AuditLogs")]
    [InlineData("/api/v1/bills/42/payments?x=1", "Bills")]
    [InlineData("/admin/errors", "Errors")]
    [InlineData("/settings/kitchen-stations", "KitchenStations")]
    [InlineData("/", null)]
    [InlineData(null, null)]
    public void Web_app_reports_get_a_module_from_the_address(string? path, string? module) =>
        ClientErrorsController.ModuleOf(path).Should().Be(module);

    private static class Thrower
    {
        public static async Task FailAsync()
        {
            await Task.Yield();
            throw new InvalidOperationException("boom");
        }
    }
}
