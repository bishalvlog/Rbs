using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Rbs.Application.Features.Access;
using Rbs.Application.Features.Auth;

namespace Rbs.Api.Controllers;

/// <summary>Login, refresh (httpOnly cookie), logout, current user, PIN login and manager override.</summary>
[Route(Base + "auth")]
public sealed class AuthController(AuthService auth, IConfiguration config) : ApiController
{
    public const string RefreshCookie = "rbs_refresh";

    [AllowAnonymous, HttpPost("login"), EnableRateLimiting("login")]
    public async Task<LoginResponse> Login(LoginRequest request, CancellationToken ct) =>
        Issue(await auth.LoginAsync(request, Request.Headers.UserAgent.ToString(), ct));

    [AllowAnonymous, HttpPost("pin-login"), EnableRateLimiting("login")]
    public async Task<LoginResponse> PinLogin(PinLoginRequest request, CancellationToken ct) =>
        Issue(await auth.PinLoginAsync(request, Request.Headers.UserAgent.ToString(), ct));

    /// <summary>
    /// Exchanges the refresh cookie for a new access token. Without a cookie (the app starting on the sign-in page,
    /// or after sign-out) this is the normal "not signed in" answer: a 401 returned directly rather than thrown, so it
    /// is cheap and does not stop an attached debugger on every page load.
    /// </summary>
    [AllowAnonymous, HttpPost("refresh")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<LoginResponse>> Refresh(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(Request.Cookies[RefreshCookie]))
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed", detail: "Session expired. Sign in again.");
        try
        {
            return Issue(await auth.RefreshAsync(Request.Cookies[RefreshCookie], ct));
        }
        catch (Application.Common.AuthenticationFailedException)
        {
            Response.Cookies.Delete(RefreshCookie, CookieOptions(null));
            throw;
        }
    }

    [AllowAnonymous, HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await auth.LogoutAsync(Request.Cookies[RefreshCookie], ct);
        Response.Cookies.Delete(RefreshCookie, CookieOptions(null));
        return NoContent();
    }

    [HttpGet("me")]
    public Task<MeDto> Me(CancellationToken ct) => auth.MeAsync(ct);

    /// <summary>The signed-in user's sidebar: the screens they may open, nested, with the actions allowed on each.</summary>
    [HttpGet("menu")]
    public Task<IReadOnlyList<UserMenuDto>> Menu([FromServices] MenuAccessService menuAccess, CancellationToken ct) => menuAccess.MyMenuAsync(ct);

    /// <summary>Users who can quick-switch with a PIN on a shared tablet.</summary>
    [AllowAnonymous, HttpGet("pin-users")]
    public Task<IReadOnlyList<PinUserDto>> PinUsers([FromQuery] int outletId, CancellationToken ct) => auth.PinUsersAsync(outletId, ct);

    /// <summary>Managers at this outlet who can approve the given permission with their PIN.</summary>
    [HttpGet("approvers")]
    public Task<IReadOnlyList<PinUserDto>> Approvers([FromQuery] string permission, CancellationToken ct) => auth.ApproversAsync(permission, ct);

    [HttpPost("verify-pin"), EnableRateLimiting("login")]
    public Task<OverrideTokenDto> VerifyPin(VerifyPinRequest request, CancellationToken ct) => auth.VerifyPinAsync(request, ct);

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(request, ct);
        return NoContent();
    }

    [HttpPost("change-pin")]
    public async Task<IActionResult> ChangePin(ChangePinRequest request, CancellationToken ct)
    {
        await auth.ChangePinAsync(request, ct);
        return NoContent();
    }

    private LoginResponse Issue(AuthResult result)
    {
        Response.Cookies.Append(RefreshCookie, result.RefreshToken, CookieOptions(result.Persistent ? result.RefreshExpiresAt : null));
        return result.Response;
    }

    private CookieOptions CookieOptions(DateTime? expires) => new()
    {
        HttpOnly = true,
        Secure = config.GetValue("Auth:SecureCookies", true),
        SameSite = SameSiteMode.Strict,
        Path = "/" + Base + "auth",
        Expires = expires,
        IsEssential = true,
    };
}
