using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Common;
using Rbs.Domain.Common;

namespace Rbs.Api.Infrastructure;

/// <summary>Maps exceptions to RFC 7807 Problem Details (NFR-OBS-02). No stack, type or SQL ever reaches the response (AC12).</summary>
public sealed class ProblemDetailsHandler(IProblemDetailsService problems, ILogger<ProblemDetailsHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        ProblemDetails problem = exception switch
        {
            FluentValidation.ValidationException v => new ValidationProblemDetails(
                v.Errors.GroupBy(e => Camel(e.PropertyName)).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray()))
            {
                Status = 400, Title = "Some fields need attention.",
            },
            NotFoundException e => new ProblemDetails { Status = 404, Title = "Not found", Detail = e.Message },
            ConflictException e => new ProblemDetails { Status = 409, Title = "Conflict", Detail = e.Message },
            DbUpdateConcurrencyException => new ProblemDetails { Status = 409, Title = "Conflict", Detail = "This record was changed by someone else. Reload it." },
            ForbiddenException e => Forbidden(e.Message, e.Permission),
            AuthenticationFailedException e => new ProblemDetails { Status = 401, Title = "Sign-in failed", Detail = e.Message },
            LockedException e => new ProblemDetails { Status = 423, Title = "Locked", Detail = e.Message, Extensions = { ["lockoutEnd"] = e.LockoutEnd } },
            DomainException e => new ProblemDetails { Status = 422, Title = "Cannot do that", Detail = e.Message, Extensions = { ["code"] = e.Code } },
            BadHttpRequestException e => new ProblemDetails { Status = e.StatusCode, Title = e.StatusCode == 413 ? "Too large" : "Bad request", Detail = e.Message },
            Rbs.Infrastructure.Tenancy.TenantNotResolvedException e => new ProblemDetails { Status = 400, Title = "Client required", Detail = e.Message },
            Rbs.Infrastructure.Tenancy.TenantUnavailableException e => new ProblemDetails { Status = 503, Title = "Client unavailable", Detail = e.Message },
            OperationCanceledException when http.RequestAborted.IsCancellationRequested => new ProblemDetails { Status = 499, Title = "Request cancelled" },
            _ => new ProblemDetails { Status = 500, Title = "Something went wrong", Detail = "Please try again. If it keeps happening, quote the reference." },
        };
        // the request's error row is written once by ErrorCaptureMiddleware, which adds referenceId to the response too
        if (RequestErrorScope.Of(http) is { } scope) scope.Exception = exception;
        if (problem.Status == 500) log.LogError(exception, "Unhandled exception");
        problem.Extensions["correlationId"] = http.TraceIdentifier;
        http.Response.StatusCode = problem.Status ?? 500;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem, Exception = exception });
    }

    public static ProblemDetails Forbidden(string message, string? permission) => new()
    {
        Status = 403,
        Title = "You don't have permission",
        Detail = message,
        Extensions =
        {
            ["permission"] = permission,
            ["overridable"] = permission is not null && Perm.Overridable.Contains(permission),
        },
    };

    private static string Camel(string name) =>
        string.Join('.', name.Split('.').Select(p => p.Length == 0 ? p : char.ToLowerInvariant(p[0]) + p[1..]));
}
