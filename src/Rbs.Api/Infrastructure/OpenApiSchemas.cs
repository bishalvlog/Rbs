using System.Reflection;
using System.Text.Json;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Rbs.Api.Infrastructure;

/// <summary>Swagger schema helpers so the generated TypeScript types (openapi-typescript) are exact.</summary>
public static class OpenApiSchemas
{
    /// <summary>Short schema ids: OrderDto, PagedResultOfBillSummaryDto.</summary>
    public static string Id(Type t) =>
        t.IsGenericType ? t.Name[..t.Name.IndexOf('`')] + "Of" + string.Concat(t.GetGenericArguments().Select(Id)) : t.Name;
}

/// <summary>Marks every non-nullable C# property as required, so optional (?) only appears in TypeScript for nullable members.</summary>
public sealed class RequiredNonNullableFilter : ISchemaFilter
{
    private readonly NullabilityInfoContext nullability = new();

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema s || s.Properties is null || s.Properties.Count == 0) return;
        foreach (var prop in context.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            if (!s.Properties.ContainsKey(name)) continue;
            var nullable = Nullable.GetUnderlyingType(prop.PropertyType) is not null
                           || (!prop.PropertyType.IsValueType && nullability.Create(prop).ReadState == NullabilityState.Nullable);
            if (nullable) continue;
            s.Required ??= new HashSet<string>();
            s.Required.Add(name);
        }
    }
}
