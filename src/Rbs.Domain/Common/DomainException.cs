namespace Rbs.Domain.Common;

/// <summary>Thrown when a business rule is broken. Mapped to HTTP 422 Problem Details.</summary>
public class DomainException(string message, string? code = null) : Exception(message)
{
    public string? Code { get; } = code;
}
