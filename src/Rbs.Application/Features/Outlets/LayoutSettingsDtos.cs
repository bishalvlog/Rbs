using FluentValidation;
using Rbs.Application.Features.Reports;

namespace Rbs.Application.Features.Outlets;

/// <summary>
/// One sidebar menu entry as the outlet arranged it. Purely presentational: hiding an entry only removes it from the
/// menu, it never grants or removes a permission (the server still checks every call).
/// </summary>
/// <param name="Key">Opaque frontend menu id, e.g. "dashboard", "tables", "settings": lowercase letters, digits, - and _.</param>
/// <param name="Label">Custom caption (up to 40 characters); null keeps the app's default caption.</param>
/// <param name="Hidden">True hides the entry from the sidebar. It does not change what the user may do.</param>
/// <param name="Section">Menu group: null (app default), "Service", "Money" or "Back office".</param>
public sealed record NavEntryDto(string Key, string? Label, bool Hidden, string? Section);

/// <summary>
/// One report in the reports list as the outlet arranged it. Purely presentational: hiding a report only removes it
/// from the list, it never grants or removes the permission to run it.
/// </summary>
/// <param name="Key">An existing report key, e.g. "daily-sales".</param>
/// <param name="Label">Custom title (up to 60 characters); null keeps the report's default title.</param>
/// <param name="Hidden">True hides the report from the list. It does not change who may run it.</param>
public sealed record ReportEntryDto(string Key, string? Label, bool Hidden);

/// <summary>
/// The outlet's sidebar menu and reports-list layout. List order is display order; an empty list means "use the app
/// defaults". Purely presentational: it never grants or removes permissions.
/// </summary>
public sealed record LayoutSettingsDto(IReadOnlyList<NavEntryDto> Nav, IReadOnlyList<ReportEntryDto> Reports);

/// <summary>
/// Replaces the outlet's sidebar menu and reports-list layout. List order is display order; send empty lists to go back
/// to the app defaults. Purely presentational: hiding an entry never grants or removes permissions.
/// </summary>
public sealed record SaveLayoutSettingsRequest(IReadOnlyList<NavEntryDto> Nav, IReadOnlyList<ReportEntryDto> Reports);

public sealed class SaveLayoutSettingsRequestValidator : AbstractValidator<SaveLayoutSettingsRequest>
{
    public const int MaxEntries = 50;
    public const int MaxNavLabel = 40;
    public const int MaxReportLabel = 60;
    public const string NavKeyPattern = "^[a-z0-9][a-z0-9_-]{0,39}$";
    public static readonly IReadOnlyList<string> Sections = ["Service", "Money", "Back office"];

    public SaveLayoutSettingsRequestValidator()
    {
        RuleFor(x => x.Nav).Cascade(CascadeMode.Stop).NotNull()
            .Must(l => l.Count <= MaxEntries).WithMessage($"The menu may have at most {MaxEntries} entries.")
            .Must(UniqueKeys).WithMessage("Each menu key may appear only once.");
        RuleForEach(x => x.Nav).NotNull().ChildRules(e =>
        {
            e.RuleFor(n => n.Key).NotEmpty().Matches(NavKeyPattern)
                .WithMessage("Menu key must be 1-40 lowercase letters, digits, - or _, starting with a letter or digit.");
            e.RuleFor(n => n.Label).Must(l => l is null || l.Trim().Length <= MaxNavLabel)
                .WithMessage($"Menu label may be at most {MaxNavLabel} characters.");
            e.RuleFor(n => n.Section).Must(s => string.IsNullOrWhiteSpace(s) || Sections.Contains(s))
                .WithMessage($"Section must be one of: {string.Join(", ", Sections)}.");
        });

        RuleFor(x => x.Reports).Cascade(CascadeMode.Stop).NotNull()
            .Must(l => l.Count <= MaxEntries).WithMessage($"The reports list may have at most {MaxEntries} entries.")
            .Must(UniqueKeys).WithMessage("Each report key may appear only once.");
        RuleForEach(x => x.Reports).NotNull().ChildRules(e =>
        {
            e.RuleFor(r => r.Key).NotEmpty().Must(k => k is not null && ReportKeys.Titles.ContainsKey(k))
                .WithMessage(r => $"'{r.Key}' is not a known report.");
            e.RuleFor(r => r.Label).Must(l => l is null || l.Trim().Length <= MaxReportLabel)
                .WithMessage($"Report label may be at most {MaxReportLabel} characters.");
        });
    }

    private static bool UniqueKeys(IReadOnlyList<NavEntryDto> list) => Unique(list.Where(e => e is not null).Select(e => e.Key));
    private static bool UniqueKeys(IReadOnlyList<ReportEntryDto> list) => Unique(list.Where(e => e is not null).Select(e => e.Key));

    private static bool Unique(IEnumerable<string?> keys)
    {
        var all = keys.Where(k => k is not null).ToList();
        return all.Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Count;
    }
}
