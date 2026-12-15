using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Purchasing;

namespace Rbs.Api.Controllers;

[Route(Base + "suppliers")]
[RequiresFeature(TenantFeatures.Purchasing)]
public sealed class SuppliersController(SupplierService suppliers) : CrudController<SupplierDto, SaveSupplierRequest>(suppliers)
{
    protected override string? ViewPermission => Perm.PurchaseManage;
    protected override string ManagePermission => Perm.PurchaseManage;
}
