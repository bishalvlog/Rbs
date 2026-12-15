using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Serilog.Context;

namespace Rbs.Api.Infrastructure;

/// <summary>Reads or creates X-Correlation-Id, echoes it and adds it to every log line (NFR-OBS-01).</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var id = context.Request.Headers[Header].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) id = Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        context.Response.Headers[Header] = id;
        using (LogContext.PushProperty("CorrelationId", id))
            await next(context);
    }
}

/// <summary>Applies X-Outlet-Id for users allowed to work on other outlets; anyone else must stay on their own outlet.</summary>
public sealed class OutletMiddleware(RequestDelegate next)
{
    public const string Header = "X-Outlet-Id";

    public async Task InvokeAsync(HttpContext context, ICurrentUser user, PermissionService permissions)
    {
        if (user.IsAuthenticated && user is CurrentUser cu
            && int.TryParse(context.Request.Headers[Header].FirstOrDefault(), out var outletId) && outletId != cu.ClaimOutletId)
        {
            if (!await permissions.HasAsync(Perm.OutletSwitch, context.RequestAborted))
                throw new ForbiddenException("You can only work on your own outlet.", Perm.OutletSwitch);
            cu.OutletOverride = outletId;
        }
        await next(context);
    }
}
