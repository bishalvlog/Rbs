using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rbs.Application.Abstractions;
using Rbs.Application.Common.ErrorLogging;
using Rbs.Infrastructure.ErrorLogging;
using Rbs.Infrastructure.Messaging;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Persistence.Providers;
using Rbs.Infrastructure.Printing;
using Rbs.Infrastructure.Rendering;
using Rbs.Infrastructure.Security;
using Rbs.Infrastructure.Services;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        // DateTime columns are zone-less (UTC by convention), like datetime2: map them to "timestamp without time zone"
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        // error log (docs/specs/error-logging.md): registered first so it starts before, and stops after, the other services
        services.Configure<ErrorLogOptions>(config.GetSection(ErrorLogOptions.Section));
        services.AddSingleton<ErrorFileSink>();
        services.AddSingleton<ErrorRecorder>();
        services.AddSingleton<IErrorRecorder>(sp => sp.GetRequiredService<ErrorRecorder>());
        services.AddHostedService(sp => sp.GetRequiredService<ErrorRecorder>());

        // database per tenant: the scope's TenantContext picks the database and its engine
        services.Configure<TenancyOptions>(config.GetSection(TenancyOptions.Section));
        services.AddSingleton<TenantStore>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddSingleton<TenantInitializer>();
        // the app opens the catalog with CatalogDbContext.Create; these registrations let "dotnet ef" find the catalog contexts
        var catalog = config.GetConnectionString("Catalog") ?? "";
        services.AddDbContext<PostgreSqlCatalogDbContext>(o => o.UseNpgsql(catalog, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly)));
        services.AddDbContext<SqlServerCatalogDbContext>(o => o.UseSqlServer(catalog, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly)));

        services.AddScoped<AuditInterceptor>();
        static string TenantDb(IServiceProvider sp) => sp.GetRequiredService<TenantContext>().Tenant.ConnectionString;
        static void Common(IServiceProvider sp, DbContextOptionsBuilder o) => o
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning))
            .AddInterceptors(sp.GetRequiredService<AuditInterceptor>());
        services.AddDbContext<PostgreSqlRbsDbContext>((sp, o) =>
            Common(sp, o.UseNpgsql(TenantDb(sp), sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly))));
        services.AddDbContext<SqlServerRbsDbContext>((sp, o) =>
            Common(sp, o.UseSqlServer(TenantDb(sp), sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly))));
        services.AddScoped<RbsDbContext>(sp => sp.GetRequiredService<TenantContext>().Tenant.Provider == DatabaseProvider.SqlServer
            ? sp.GetRequiredService<SqlServerRbsDbContext>()
            : sp.GetRequiredService<PostgreSqlRbsDbContext>());
        services.AddScoped<IRbsDbContext>(sp => sp.GetRequiredService<RbsDbContext>());
        services.AddScoped<ISequenceService, SequenceService>();
        services.AddScoped<DbInitializer>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddScoped<ITokenService, TokenService>();

        services.AddSingleton<IDocumentRenderer, DocumentRenderer>();
        services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.Section));
        services.Configure<SmsOptions>(config.GetSection(SmsOptions.Section));
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddHttpClient<ISmsSender, HttpSmsSender>();

        services.AddSingleton<KotPrintQueue>();
        services.AddScoped<IKotPrintQueue, TenantKotPrintQueue>();
        services.AddHostedService(sp => sp.GetRequiredService<KotPrintQueue>());
        services.AddHostedService<NoShowService>();
        services.AddErrorLogJobs(config);
        return services;
    }
}
