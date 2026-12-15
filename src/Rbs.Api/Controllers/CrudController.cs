using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Common;
using Rbs.Application.Common.Crud;

namespace Rbs.Api.Controllers;

/// <summary>
/// The standard endpoints over an <see cref="ICrudService{TDto,TSave}"/>:
/// GET (all), GET page?page=&amp;pageSize=&amp;search=, GET {id}, POST, PUT {id}, DELETE {id}.
/// A derived controller only adds [Route] and its permissions: reads need <see cref="ViewPermission"/> (null = any signed-in
/// user), writes need <see cref="ManagePermission"/>. Bodies are validated by ValidationFilter like every other action.
/// </summary>
public abstract class CrudController<TDto, TSave>(ICrudService<TDto, TSave> service) : ApiController
{
    protected abstract string? ViewPermission { get; }
    protected abstract string ManagePermission { get; }

    [HttpGet]
    public async Task<IReadOnlyList<TDto>> GetAll(CancellationToken ct)
    {
        await DemandAsync(ViewPermission, ct);
        return await service.GetAllAsync(ct);
    }

    [HttpGet("page")]
    public async Task<PagedResult<TDto>> GetPage([FromQuery] int page = 1, [FromQuery] int pageSize = 50, [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        await DemandAsync(ViewPermission, ct);
        return await service.GetPageAsync(new PageQuery(page, pageSize), search, ct);
    }

    [HttpGet("{id:int}")]
    public async Task<TDto> Get(int id, CancellationToken ct)
    {
        await DemandAsync(ViewPermission, ct);
        return await service.GetAsync(id, ct);
    }

    [HttpPost]
    public async Task<TDto> Create(TSave request, CancellationToken ct)
    {
        await DemandAsync(ManagePermission, ct);
        return await service.CreateAsync(request, ct);
    }

    [HttpPut("{id:int}")]
    public async Task<TDto> Update(int id, TSave request, CancellationToken ct)
    {
        await DemandAsync(ManagePermission, ct);
        return await service.UpdateAsync(id, request, ct);
    }

    [HttpDelete("{id:int}"), ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await DemandAsync(ManagePermission, ct);
        await service.DeleteAsync(id, ct);
        return NoContent();
    }

    // checked in code rather than with [HasPermission], so each derived controller can choose its own permissions
    private Task DemandAsync(string? permission, CancellationToken ct) => permission is null
        ? Task.CompletedTask
        : HttpContext.RequestServices.GetRequiredService<PermissionService>().DemandAsync(permission, ct);
}
