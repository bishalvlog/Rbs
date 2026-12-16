using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Rbs.Api.Hubs;
using Rbs.Api.Infrastructure;
using Rbs.Application;
using Rbs.Application.Abstractions;
using Rbs.Infrastructure;
using Rbs.Infrastructure.Security;
using Rbs.Infrastructure.Tenancy;
using Hangfire;
using Rbs.Api.Controllers;
using Rbs.Infrastructure.ErrorLogging;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, services, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}")
    .WriteTo.Sink(new ErrorLogSink(services))); // warnings and errors of the app also go to the ErrorLogs table

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
builder.Services.AddScoped<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddScoped<IBillLinkService, BillLinkService>();
builder.Services.AddDataProtection();

// Authentication: 15-minute JWT access tokens (FR-AUTH-01); SignalR passes the token in the query string.
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 characters. Set it with the Jwt__Key environment variable.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = "unique_name",
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            var token = ctx.Request.Query["access_token"];
            var path = ctx.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(token) && (path.StartsWithSegments("/hubs") || path.StartsWithSegments(HangfireDashboardAuthorization.Path))) ctx.Token = token;
            // the background jobs dashboard keeps its token in a cookie limited to /hangfire
            else if (path.StartsWithSegments(HangfireDashboardAuthorization.Path) && ctx.Request.Cookies[HangfireDashboardAuthorization.Cookie] is { Length: > 0 } kept) ctx.Token = kept;
            return Task.CompletedTask;
        },
    };
});
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionHandler>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, ProblemAuthorizationResultHandler>();
builder.Services.AddAuthorization();

builder.Services.AddControllers(o => o.Filters.Add<ValidationFilter>())
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.JsonSerializerOptions.Converters.Add(new UtcDateTimeConverter());
    })
    .ConfigureApiBehaviorOptions(o => o.SuppressModelStateInvalidFilter = false);
builder.Services.AddSignalR(o => Microsoft.AspNetCore.SignalR.HubOptionsExtensions.AddFilter<ErrorLogHubFilter>(o)).AddJsonProtocol(o =>
{
    o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.PayloadSerializerOptions.Converters.Add(new UtcDateTimeConverter());
});
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ErrorCaptureMiddleware.Customize);
builder.Services.AddExceptionHandler<ProblemDetailsHandler>();

// Rate limiting on login and PIN checks (NFR-SEC-04).
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimit:LoginPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    // web app error reports (docs/specs/error-logging.md AC19)
    o.AddPolicy(ClientErrorsController.RateLimitPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimit:ClientErrorsPerMinute", 30), Window = TimeSpan.FromMinutes(1) }));
});

// CORS whitelist (NFR-SEC-04). Not needed when Nginx serves the app and the API on one origin.
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
    .WithExposedHeaders(CorrelationIdMiddleware.Header, "Content-Disposition")));

builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "Restaurant Billing System API", Version = "v1" });
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", Description = "Access token from POST /api/v1/auth/login",
    });
    o.AddSecurityRequirement(doc => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", doc)] = [] });
    var xml = Path.Combine(AppContext.BaseDirectory, "Rbs.Api.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.CustomSchemaIds(OpenApiSchemas.Id);
    o.SupportNonNullableReferenceTypes();
    o.SchemaFilter<RequiredNonNullableFilter>();
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ErrorCaptureMiddleware>(); // saves each failed request once, after its response is final
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts(); // NFR-SEC-01
    if (app.Configuration.GetValue("Https:Redirect", false)) app.UseHttpsRedirection();
}
if (app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
{
    app.UseSwagger();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/swagger/v1/swagger.json", "RBS API v1"));
}
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantMiddleware>();
app.UseMiddleware<OutletMiddleware>();
app.UseAuthorization();
if (HangfireSetup.Enabled(app.Configuration))
    app.UseHangfireDashboard(HangfireDashboardAuthorization.Path, new DashboardOptions
    {
        AsyncAuthorization = [new HangfireDashboardAuthorization()],
        DisplayStorageConnectionString = false, // never show the connection string (AC13)
        DashboardTitle = "RBS background jobs",
        AppPath = "/admin/errors",
    });

app.MapControllers();
app.MapHub<KitchenHub>("/hubs/kitchen");
app.MapHub<TablesHub>("/hubs/tables");
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
    await app.Services.GetRequiredService<TenantInitializer>().InitializeAsync();

app.Run();

public partial class Program;
