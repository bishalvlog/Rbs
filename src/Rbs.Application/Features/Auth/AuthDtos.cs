using FluentValidation;

namespace Rbs.Application.Features.Auth;

public sealed record LoginRequest(string Username, string Password, bool RememberMe = false);
public sealed record PinLoginRequest(int UserId, string Pin);
public sealed record LoginResponse(string AccessToken, DateTime ExpiresAt, bool MustChangePassword);
public sealed record AuthResult(LoginResponse Response, string RefreshToken, DateTime RefreshExpiresAt, bool Persistent);

public sealed record OutletRef(int OutletId, string Name);
public sealed record MeDto(
    int UserId, string Username, string DisplayName, string Role, int OutletId, string OutletName,
    IReadOnlyList<string> Permissions, bool MustChangePassword, bool HasPin, IReadOnlyList<OutletRef> Outlets,
    string Tenant, IReadOnlyList<string> Features);

public sealed record VerifyPinRequest(int ApproverUserId, string Pin, string Permission);
public sealed record OverrideTokenDto(string Token, DateTime ExpiresAt, string ApproverName);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record ChangePinRequest(string CurrentPassword, string NewPin);
public sealed record PinUserDto(int UserId, string DisplayName, string Role);

public static class CredentialRules
{
    public static IRuleBuilderOptions<T, string> StrongPassword<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MinimumLength(8).MaximumLength(100)
            .Matches("[A-Za-z]").WithMessage("Password must contain a letter.")
            .Matches("[0-9]").WithMessage("Password must contain a digit.");

    public static IRuleBuilderOptions<T, string> ValidPin<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().Matches("^[0-9]{4,6}$").WithMessage("PIN must be 4 to 6 digits.");
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(100);
    }
}

public sealed class PinLoginRequestValidator : AbstractValidator<PinLoginRequest>
{
    public PinLoginRequestValidator()
    {
        RuleFor(x => x.UserId).GreaterThan(0);
        RuleFor(x => x.Pin).ValidPin();
    }
}

public sealed class VerifyPinRequestValidator : AbstractValidator<VerifyPinRequest>
{
    public VerifyPinRequestValidator()
    {
        RuleFor(x => x.ApproverUserId).GreaterThan(0);
        RuleFor(x => x.Pin).ValidPin();
        RuleFor(x => x.Permission).NotEmpty().Must(Common.Perm.Overridable.Contains)
            .WithMessage("This permission cannot be granted with a PIN.");
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).StrongPassword().NotEqual(x => x.CurrentPassword)
            .WithMessage("The new password must be different.");
    }
}

public sealed class ChangePinRequestValidator : AbstractValidator<ChangePinRequest>
{
    public ChangePinRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPin).ValidPin();
    }
}
