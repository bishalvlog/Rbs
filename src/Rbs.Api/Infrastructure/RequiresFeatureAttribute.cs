using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Rbs.Application.Abstractions;

namespace Rbs.Api.Infrastructure;

/// <summary>Answers 403 when the client (tenant) does not have the optional module switched on (see TenantFeatures).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequiresFeatureAttribute(string feature) : Attribute, IResourceFilter
{
    public string Feature { get; } = feature;

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var tenant = context.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
        if (tenant.HasFeature(Feature)) return;
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = 403,
            Title = "Not enabled",
            Detail = $"The '{Feature}' module is not enabled for this client.",
            Extensions = { ["feature"] = Feature, ["correlationId"] = context.HttpContext.TraceIdentifier },
        }) { StatusCode = 403 };
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}
