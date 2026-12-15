namespace Rbs.Application.Common;

public class NotFoundException(string entity, object key)
    : Exception($"{entity} {key} was not found.");

/// <summary>Optimistic concurrency or duplicate conflicts (HTTP 409).</summary>
public class ConflictException(string message) : Exception(message);

/// <summary>Permission missing and no valid manager override (HTTP 403).</summary>
public class ForbiddenException(string message, string? permission = null) : Exception(message)
{
    public string? Permission { get; } = permission;
}

/// <summary>Login refused because the account or PIN is locked (HTTP 423).</summary>
public class LockedException(string message, DateTime lockoutEnd) : Exception(message)
{
    public DateTime LockoutEnd { get; } = lockoutEnd;
}

/// <summary>Credentials rejected (HTTP 401).</summary>
public class AuthenticationFailedException(string message) : Exception(message);
