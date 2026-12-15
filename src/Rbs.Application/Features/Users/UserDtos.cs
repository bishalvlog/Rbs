using FluentValidation;
using Rbs.Application.Features.Auth;

namespace Rbs.Application.Features.Users;

public sealed record UserDto(int UserId, string Username, string? Email, int RoleId, string Role, int? StaffId,
    string DisplayName, bool IsActive, bool HasPin, DateTime? LastLoginAt, DateTime? LockoutEnd, int OutletId);
public sealed record CreateUserRequest(string Username, string? Email, int RoleId, int? StaffId, string Password, string? Pin);
public sealed record UpdateUserRequest(string? Email, int RoleId, int? StaffId, bool IsActive);
public sealed record ResetPasswordRequest(string TemporaryPassword);
public sealed record SetPinRequest(string Pin);

/// <param name="IsSuperAdmin">The built-in Admin role, which always has every permission and cannot be edited or deleted.</param>
/// <param name="AllOutlets">Global access: users of this role may work on every outlet (the outlet.switch permission).</param>
public sealed record RoleDto(int RoleId, string Name, string? Description, IReadOnlyList<string> Permissions, int UserCount, bool IsSuperAdmin,
    bool AllOutlets);

/// <param name="AllOutlets">true/false grants or removes access to every outlet; null leaves it as the Permissions list says.</param>
public sealed record SaveRoleRequest(string Name, string? Description, IReadOnlyList<string> Permissions, bool? AllOutlets = null);
/// <summary>Group: the module part of the code ("bill" for "bill.void"), for grouping checkboxes in the role editor.</summary>
public sealed record PermissionDto(string Code, string? Description, string Group);

public sealed record StaffDto(int StaffId, string FullName, string? Designation, string? Phone, DateOnly? JoinDate, bool IsActive, int? UserId, string? Username);
public sealed record SaveStaffRequest(string FullName, string? Designation, string? Phone, DateOnly? JoinDate, bool IsActive);

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().MaximumLength(50).Matches("^[A-Za-z0-9._-]+$")
            .WithMessage("Username may contain letters, digits, dot, dash and underscore.");
        RuleFor(x => x.Email).EmailAddress().MaximumLength(150).When(x => !string.IsNullOrEmpty(x.Email));
        RuleFor(x => x.RoleId).GreaterThan(0);
        RuleFor(x => x.Password).StrongPassword();
        RuleFor(x => x.Pin!).ValidPin().When(x => !string.IsNullOrEmpty(x.Pin));
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.Email).EmailAddress().MaximumLength(150).When(x => !string.IsNullOrEmpty(x.Email));
        RuleFor(x => x.RoleId).GreaterThan(0);
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator() => RuleFor(x => x.TemporaryPassword).StrongPassword();
}

public sealed class SetPinRequestValidator : AbstractValidator<SetPinRequest>
{
    public SetPinRequestValidator() => RuleFor(x => x.Pin).ValidPin();
}

public sealed class SaveRoleRequestValidator : AbstractValidator<SaveRoleRequest>
{
    public SaveRoleRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Description).MaximumLength(200);
        RuleForEach(x => x.Permissions).Must(p => Common.Perm.Descriptions.ContainsKey(p)).WithMessage("Unknown permission '{PropertyValue}'.");
    }
}

public sealed class SaveStaffRequestValidator : AbstractValidator<SaveStaffRequest>
{
    public SaveStaffRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Designation).MaximumLength(50);
        RuleFor(x => x.Phone).MaximumLength(20).Matches("^[0-9+\\- ]*$").WithMessage("Phone may contain digits, +, - and spaces.");
    }
}
