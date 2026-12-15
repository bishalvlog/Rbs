using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rbs.Application.Abstractions;
using Rbs.Infrastructure.Messaging;
using Rbs.Infrastructure.Persistence;
using Rbs.Infrastructure.Printing;
using Rbs.Infrastructure.Rendering;
using Rbs.Infrastructure.Security;
using Rbs.Infrastructure.Services;

namespace Rbs.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var cs = config.GetConnectionString("Rbs") ?? throw new InvalidOperationException("ConnectionStrings:Rbs is missing.");
        var provider = DatabaseProviders.FromConfig(config);
        // DateTime columns are zone-less (UTC by convention), like datetime2: map them to "timestamp without time zone"
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        services.AddScoped<AuditInterceptor>();
        void Common(IServiceProvider sp, DbContextOptionsBuilder o) => o
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning))
            .AddInterceptors(sp.GetRequiredService<AuditInterceptor>());
        if (provider == DatabaseProvider.SqlServer)
            services.AddDbContext<RbsDbContext, SqlServerRbsDbContext>((sp, o) =>
                Common(sp, o.UseSqlServer(cs, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly))));
        else
            services.AddDbContext<RbsDbContext, PostgreSqlRbsDbContext>((sp, o) =>
                Common(sp, o.UseNpgsql(cs, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly))));
        services.AddScoped<IRbsDbContext>(sp => sp.GetRequiredService<RbsDbContext>());
        services.AddScoped<ISequenceService, SequenceService>();
        services.AddScoped<DbInitializer>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClock, SystemClock>();
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.AddSingleton<IPasswordService, PasswordService>();
        services.AddSingleton<ITokenService, TokenService>();

        services.AddSingleton<IDocumentRenderer, DocumentRenderer>();
        services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.Section));
        services.Configure<SmsOptions>(config.GetSection(SmsOptions.Section));
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddHttpClient<ISmsSender, HttpSmsSender>();

        services.AddSingleton<KotPrintQueue>();
        services.AddSingleton<IKotPrintQueue>(sp => sp.GetRequiredService<KotPrintQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<KotPrintQueue>());
        services.AddHostedService<NoShowService>();
        return services;
    }
}
