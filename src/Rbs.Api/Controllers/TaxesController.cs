using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

[Route(Base + "taxes")]
public sealed class TaxesController(TaxService taxes) : CrudController<TaxDto, SaveTaxRequest>(taxes)
{
    protected override string? ViewPermission => Perm.MenuView;
    protected override string ManagePermission => Perm.SettingsManage;
}
