using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Rbs.Application.Abstractions;
using Rbs.Infrastructure.Security;

namespace Rbs.Api.Infrastructure;

/// <summary>Reads the signed-in user from the JWT. The outlet can be switched with X-Outlet-Id by users with outlet.switch (see OutletMiddleware).</summary>
public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public int UserId => int.TryParse(Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

    public int ClaimOutletId => int.TryParse(Principal?.FindFirstValue(RbsClaims.Outlet), out var id) ? id : 0;

    public int? OutletOverride { get; set; }

    public int OutletId => OutletOverride ?? ClaimOutletId;

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public int? ApprovedByUserId { get; set; }

    public string? OverrideToken => accessor.HttpContext?.Request.Headers["X-Override-Token"].FirstOrDefault();
}
