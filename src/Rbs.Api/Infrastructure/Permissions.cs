using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using Rbs.Application.Common;

namespace Rbs.Api.Infrastructure;

/// <summary>Requires a permission code on an endpoint (FR-AUTH-03). Usage: [HasPermission(Perm.BillVoid)].</summary>
/// <summary>Requires a permission; several codes joined by <see cref="AnyOf"/> allow any one of them.</summary>
public sealed class HasPermissionAttribute(string permission) : AuthorizeAttribute(PermissionPolicyProvider.Prefix + permission)
{
    public const char AnyOf = '|';
}

public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public const string Prefix = "perm:";

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(Prefix, StringComparison.Ordinal)) return await base.GetPolicyAsync(policyName);
        return new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(policyName[Prefix.Length..])).Build();
    }
}

/// <summary>Checks the user's role permissions, or a one-action manager override for PIN-able actions (FR-AUTH-05).</summary>
public sealed class PermissionHandler(IHttpContextAccessor accessor) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var http = accessor.HttpContext;
        if (http is null || context.User.Identity?.IsAuthenticated != true) return;
        var permissions = http.RequestServices.GetRequiredService<PermissionService>();
        var codes = requirement.Permission.Split(HasPermissionAttribute.AnyOf);
        foreach (var code in codes.SkipLast(1))
        {
            if (!await permissions.HasAsync(code, http.RequestAborted)) continue;
            context.Succeed(requirement);
            return;
        }
        try
        {
            // The last code also honours a manager override token, and explains why access was denied.
            await permissions.DemandAsync(codes[^1], http.RequestAborted);
            context.Succeed(requirement);
        }
        catch (ForbiddenException e)
        {
            http.Items["rbs:forbidden"] = e.Message;
        }
    }
}

/// <summary>Writes a Problem Details body for 401/403 so the client knows which permission is missing and whether a PIN can grant it.</summary>
public sealed class ProblemAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden)
        {
            var perm = result.AuthorizationFailure?.FailedRequirements.OfType<PermissionRequirement>().FirstOrDefault()?.Permission;
            var problem = ProblemDetailsHandler.Forbidden(context.Items["rbs:forbidden"] as string ?? "You don't have permission for this action.", perm);
            problem.Extensions["correlationId"] = context.TraceIdentifier;
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
            return;
        }
        if (result.Challenged)
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new { type = "about:blank", title = "Sign in required", status = 401, correlationId = context.TraceIdentifier },
                (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
            return;
        }
        await _default.HandleAsync(next, context, policy, result);
    }
}
