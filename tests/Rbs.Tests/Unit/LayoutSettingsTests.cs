using FluentValidation.TestHelper;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Reports;

namespace Rbs.Tests.Unit;

/// <summary>Sidebar menu and reports-list layout: request validation, normalisation and tolerant reading of stored JSON.</summary>
public class LayoutSettingsTests
{
    private readonly SaveLayoutSettingsRequestValidator validator = new();

    private static SaveLayoutSettingsRequest Request(IReadOnlyList<NavEntryDto>? nav = null, IReadOnlyList<ReportEntryDto>? reports = null) =>
        new(nav ?? [new NavEntryDto("dashboard", null, false, null)], reports ?? [new ReportEntryDto(ReportKeys.DailySales, null, false)]);

    [Fact]
    public void A_valid_layout_passes()
    {
        var r = Request(
            [new("dashboard", "Home", false, "Service"), new("tables", null, true, "Money"), new("settings_2", "  ", false, "Back office")],
            [new(ReportKeys.DailySales, "Sales", false), new(ReportKeys.Wastage, null, true)]);
        validator.TestValidate(r).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Empty_lists_mean_app_defaults_and_are_valid() =>
        validator.TestValidate(new SaveLayoutSettingsRequest([], [])).ShouldNotHaveAnyValidationErrors();

    [Fact]
    public void Null_lists_are_refused()
    {
        var res = validator.TestValidate(new SaveLayoutSettingsRequest(null!, null!));
        res.ShouldHaveValidationErrorFor(x => x.Nav);
        res.ShouldHaveValidationErrorFor(x => x.Reports);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Dashboard")]
    [InlineData("-dash")]
    [InlineData("dash board")]
    [InlineData("dash.board")]
    [InlineData("a12345678901234567890123456789012345678901")] // 42 characters
    public void Bad_nav_keys_are_refused(string key) =>
        validator.TestValidate(Request(nav: [new(key, null, false, null)])).IsValid.Should().BeFalse();

    [Theory]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("purchase-orders")]
    [InlineData("kot_screen")]
    [InlineData("a123456789012345678901234567890123456789")] // 40 characters
    public void Good_nav_keys_pass(string key) =>
        validator.TestValidate(Request(nav: [new(key, null, false, null)])).IsValid.Should().BeTrue();

    [Fact]
    public void Duplicate_nav_keys_are_refused() =>
        validator.TestValidate(Request(nav: [new("tables", null, false, null), new("tables", "Again", true, null)]))
            .ShouldHaveValidationErrorFor(x => x.Nav);

    [Fact]
    public void Duplicate_report_keys_are_refused() =>
        validator.TestValidate(Request(reports: [new(ReportKeys.DailySales, null, false), new(ReportKeys.DailySales, "x", true)]))
            .ShouldHaveValidationErrorFor(x => x.Reports);

    [Theory]
    [InlineData("no-such-report")]
    [InlineData("DAILY-SALES")]
    [InlineData("")]
    public void Unknown_report_keys_are_refused(string key) =>
        validator.TestValidate(Request(reports: [new(key, null, false)])).IsValid.Should().BeFalse();

    [Fact]
    public void Every_existing_report_key_is_accepted() =>
        validator.TestValidate(Request(reports: ReportKeys.Titles.Keys.Select(k => new ReportEntryDto(k, null, false)).ToList()))
            .ShouldNotHaveAnyValidationErrors();

    [Theory]
    [InlineData("service")]
    [InlineData("Kitchen")]
    [InlineData("Backoffice")]
    public void Unknown_sections_are_refused(string section) =>
        validator.TestValidate(Request(nav: [new("tables", null, false, section)])).IsValid.Should().BeFalse();

    [Fact]
    public void More_than_50_entries_are_refused()
    {
        var nav = Enumerable.Range(0, 51).Select(i => new NavEntryDto($"item-{i}", null, false, null)).ToList();
        validator.TestValidate(Request(nav: nav)).ShouldHaveValidationErrorFor(x => x.Nav);
        validator.TestValidate(Request(nav: nav.Take(50).ToList())).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Labels_longer_than_the_limit_are_refused()
    {
        validator.TestValidate(Request(nav: [new("tables", new string('x', 41), false, null)])).IsValid.Should().BeFalse();
        validator.TestValidate(Request(nav: [new("tables", "  " + new string('x', 40) + "  ", false, null)])).IsValid.Should().BeTrue("labels are trimmed");
        validator.TestValidate(Request(reports: [new(ReportKeys.ItemSales, new string('x', 61), false)])).IsValid.Should().BeFalse();
        validator.TestValidate(Request(reports: [new(ReportKeys.ItemSales, new string('x', 60), false)])).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Blank_labels_and_sections_become_null_and_labels_are_trimmed_keeping_order()
    {
        var layout = LayoutSettingsService.Normalize(new SaveLayoutSettingsRequest(
            [new("tables", "   ", true, " "), new("dashboard", "  Home ", false, "Service")],
            [new(ReportKeys.Wastage, "", false), new(ReportKeys.DailySales, " Sales ", true)]));
        layout.Nav.Should().Equal(new NavEntryDto("tables", null, true, null), new NavEntryDto("dashboard", "Home", false, "Service"));
        layout.Reports.Should().Equal(new ReportEntryDto(ReportKeys.Wastage, null, false), new ReportEntryDto(ReportKeys.DailySales, "Sales", true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"nav\":\"oops\"}")]
    [InlineData("{\"nav\":[{\"key\":\"tables\",\"hidden\":\"yes\"}]}")]
    public void Missing_or_corrupted_stored_json_reads_as_empty_lists(string? json)
    {
        var layout = LayoutSettingsService.Parse(json);
        layout.Nav.Should().BeEmpty();
        layout.Reports.Should().BeEmpty();
    }

    [Fact]
    public void Stored_json_round_trips_and_drops_reports_that_no_longer_exist()
    {
        var saved = LayoutSettingsService.Normalize(new SaveLayoutSettingsRequest(
            [new("tables", "Floor", true, "Service"), new("dashboard", null, false, null)],
            [new(ReportKeys.ItemSales, "Items", false)]));
        var json = System.Text.Json.JsonSerializer.Serialize(saved, LayoutSettingsService.Json);
        json.Should().Contain("\"nav\":").And.Contain("\"key\":\"tables\"", "stored JSON is camelCase");

        var read = LayoutSettingsService.Parse(json);
        read.Nav.Should().Equal(saved.Nav);
        read.Reports.Should().Equal(saved.Reports);

        LayoutSettingsService.Parse("{\"nav\":[{\"key\":\"tables\"},{\"label\":\"no key\"},null],\"reports\":[{\"key\":\"gone-report\"},{\"key\":\"wastage\",\"hidden\":true}]}")
            .Should().BeEquivalentTo(new LayoutSettingsDto([new("tables", null, false, null)], [new(ReportKeys.Wastage, null, true)]));
    }
}
