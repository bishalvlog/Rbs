using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

[Route(Base + "printers")]
public sealed class PrintersController(PrinterService printers) : CrudController<PrinterDto, SavePrinterRequest>(printers)
{
    protected override string? ViewPermission => Perm.SettingsManage;
    protected override string ManagePermission => Perm.SettingsManage;
}
