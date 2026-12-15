using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Reports;

namespace Rbs.Api.Controllers;

[Route(Base + "dashboard")]
[HasPermission(Perm.ReportView)]
public sealed class DashboardController(ReportService reports) : ApiController
{
    /// <summary>Today's sales, bills, average bill, open tables, top items, hourly sales, payment split, low stock (FR-RPT-01, FR-INV-04).</summary>
    [HttpGet("summary")] public Task<DashboardSummaryDto> Summary([FromQuery] DateOnly? date, CancellationToken ct) => reports.DashboardAsync(date, ct);
}
