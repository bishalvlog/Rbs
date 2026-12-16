using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Infrastructure.Security;
using Rbs.Infrastructure.Tenancy;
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

/// <summary>
/// Picks the tenant (client) of an /api or /hubs request in Multi mode: the "tenant" claim of a signed-in user, otherwise
/// the X-Tenant header or ?tenant= (login, refresh, public bill links). A signed-in user cannot name another tenant.
/// </summary>
public sealed class TenantMiddleware(RequestDelegate next, IOptions<TenancyOptions> options, IConfiguration config)
{
    // unknown client codes per IP per minute; past the limit the IP gets 429 without touching the catalog
    private readonly PartitionedRateLimiter<string> _misses = PartitionedRateLimiter.Create<string, string>(ip =>
        RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimit:UnknownTenantPerMinute", 10), Window = TimeSpan.FromMinutes(1),
        }));

    public async Task InvokeAsync(HttpContext context, TenantContext tenant, TenantStore store, TenantInitializer initializer)
    {
        var path = context.Request.Path;
        if (!store.IsMulti || !(path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments(HangfireDashboardAuthorization.Path)))
        {
            await next(context);
            return;
        }

        var claimed = context.User.FindFirstValue(RbsClaims.Tenant);
        var requested = context.Request.Headers[options.Value.Header].FirstOrDefault() ?? context.Request.Query["tenant"].FirstOrDefault();
        if (claimed is not null && requested is not null && !string.Equals(claimed, requested, StringComparison.OrdinalIgnoreCase))
        {
            await Problem(context, 403, "Wrong client", "This sign-in belongs to another client.");
            return;
        }
        var code = claimed ?? requested;
        if (string.IsNullOrWhiteSpace(code))
        {
            await Problem(context, 400, "Client required", $"Send the {options.Value.Header} header with the client code.");
            return;
        }
        code = code.Trim().ToLowerInvariant();
        if (!TenantStore.IsValidCode(code))
        {
            await Problem(context, 400, "Invalid client code", $"Client codes are {TenantStore.CodeRule}.");
            return;
        }
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        // known clients always pass: tablets of one restaurant share an IP, and one bad tablet must not lock out the rest
        using (var room = _misses.AttemptAcquire(ip, 0))
        {
            if (!room.IsAcquired && !store.IsKnown(code))
            {
                await Problem(context, 429, "Too many requests", "Too many unknown client codes. Try again in a minute.");
                return;
            }
        }
        var found = await store.FindAsync(code, context.RequestAborted);
        if (found is not { IsActive: true })
        {
            _misses.AttemptAcquire(ip).Dispose();
            await Problem(context, 404, "Unknown client", $"There is no active client '{code}'.");
            return;
        }

        tenant.Set(found);
        await initializer.EnsureInitializedAsync(found, context.RequestAborted); // a client added at runtime is migrated here
        using (LogContext.PushProperty("Tenant", found.Code))
            await next(context);
    }

    private static Task Problem(HttpContext context, int status, string title, string detail) =>
        Results.Problem(detail, statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["correlationId"] = context.TraceIdentifier }).ExecuteAsync(context);
}

/// <summary>Applies X-Outlet-Id for users allowed to work on other outlets; anyone else must stay on their own outlet.</summary>
public sealed class OutletMiddleware(RequestDelegate next)
{
    public const string Header = "X-Outlet-Id";

    public async Task InvokeAsync(HttpContext context, ICurrentUser user)
    {
        if (user.IsAuthenticated && user is CurrentUser cu
            && int.TryParse(context.Request.Headers[Header].FirstOrDefault(), out var outletId) && outletId != cu.ClaimOutletId)
        {
            // resolved only here: it opens the tenant database, which requests outside /api do not have
            var permissions = context.RequestServices.GetRequiredService<PermissionService>();
            if (!await permissions.HasAsync(Perm.OutletSwitch, context.RequestAborted))
                throw new ForbiddenException("You can only work on your own outlet.", Perm.OutletSwitch);
            cu.OutletOverride = outletId;
        }
        await next(context);
    }
}
