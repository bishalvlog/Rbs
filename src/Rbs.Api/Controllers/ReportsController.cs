using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Reports;

namespace Rbs.Api.Controllers;

[Route(Base + "reports")]
[HasPermission(Perm.ReportView)]
public sealed class ReportsController(ReportService reports, IDocumentRenderer renderer) : ApiController
{
    /// <summary>Daily sales report (backend endpoint table).</summary>
    [HttpGet("sales")] public Task<ReportResult> Sales([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        reports.RunAsync(ReportKeys.DailySales, new ReportQuery(from, to, null), ct);

    /// <summary>Sales VAT register by fiscal month, e.g. month=2083-08 (FR-RPT-03).</summary>
    [HttpGet("vat-register")] public Task<ReportResult> VatRegister([FromQuery] string month, CancellationToken ct) =>
        reports.RunAsync(ReportKeys.SalesVatRegister, new ReportQuery(null, null, month), ct);

    [HttpGet("catalog")] public IReadOnlyDictionary<string, string> Catalog() => ReportKeys.Titles;

    [HttpGet("{key}")] public Task<ReportResult> Run(string key, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? month, CancellationToken ct) =>
        reports.RunAsync(key, new ReportQuery(from, to, month), ct);

    /// <summary>Export any report as pdf or xlsx (FR-RPT-05).</summary>
    [HttpGet("{key}/export")]
    public async Task<IActionResult> Export(string key, [FromQuery] string format, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? month, CancellationToken ct)
    {
        var report = await reports.RunAsync(key, new ReportQuery(from, to, month), ct);
        var file = format?.ToLowerInvariant() switch
        {
            "pdf" => renderer.ReportPdf(report),
            "xlsx" => renderer.ReportExcel(report),
            _ => throw new Domain.Common.DomainException("Format must be pdf or xlsx."),
        };
        return File(file.Content, file.ContentType, file.FileName);
    }
}
