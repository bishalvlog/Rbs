using Microsoft.Extensions.DependencyInjection;

namespace Rbs.Infrastructure.Tenancy;

public static class TenantScopes
{
    /// <summary>A DI scope working for <paramref name="tenant"/>: its RbsDbContext opens that tenant's database.</summary>
    public static AsyncServiceScope CreateTenantScope(this IServiceScopeFactory scopes, Tenant tenant)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant);
        return scope;
    }
}
