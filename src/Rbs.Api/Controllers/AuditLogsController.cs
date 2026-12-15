using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.AuditLogs;

namespace Rbs.Api.Controllers;

[Route(Base + "audit-logs")]
[HasPermission(Perm.AuditView)]
public sealed class AuditLogsController(AuditLogService audit) : ApiController
{
    [HttpGet]
    public Task<PagedResult<AuditLogDto>> Search([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? user, [FromQuery] string? action,
        [FromQuery] string? entity, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        audit.SearchAsync(from, to, user, action, entity, new PageQuery(page, pageSize), ct);

    [HttpGet("actions")] public Task<IReadOnlyList<string>> Actions(CancellationToken ct) => audit.ActionsAsync(ct);
    [HttpGet("entities")] public Task<IReadOnlyList<string>> Entities(CancellationToken ct) => audit.EntitiesAsync(ct);
}
