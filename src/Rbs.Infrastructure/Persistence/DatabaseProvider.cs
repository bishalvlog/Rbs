using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Rbs.Infrastructure.Persistence;

/// <summary>
/// The database engine the API runs on, chosen with "Database:Provider". EF Core migrations are provider-specific SQL, so
/// the single Rbs.Migrations assembly keeps one migration set per engine, each bound to its own context type below.
/// </summary>
public enum DatabaseProvider
{
    PostgreSql,
    SqlServer,
}

/// <summary>RbsDbContext on PostgreSQL; owns the migrations in Rbs.Migrations/PostgreSql.</summary>
public sealed class PostgreSqlRbsDbContext(DbContextOptions<PostgreSqlRbsDbContext> options) : RbsDbContext(options);

/// <summary>RbsDbContext on SQL Server; owns the migrations in Rbs.Migrations/SqlServer.</summary>
public sealed class SqlServerRbsDbContext(DbContextOptions<SqlServerRbsDbContext> options) : RbsDbContext(options);

public static class DatabaseProviders
{
    public const string MigrationsAssembly = "Rbs.Migrations";

    public static DatabaseProvider FromConfig(IConfiguration config)
    {
        var name = config["Database:Provider"];
        if (string.IsNullOrWhiteSpace(name)) return DatabaseProvider.PostgreSql;
        return Enum.TryParse<DatabaseProvider>(name, ignoreCase: true, out var p)
            ? p
            : throw new InvalidOperationException($"Database:Provider '{name}' is not supported. Use PostgreSql or SqlServer.");
    }

    public static DatabaseProvider Of(DbContext db) => db.Database.IsSqlServer() ? DatabaseProvider.SqlServer : DatabaseProvider.PostgreSql;

    /// <summary>
    /// Index filters are written in PostgreSQL syntax ("Column", true/false) and rewritten here for SQL Server ([Column], 1/0).
    /// </summary>
    public static string? Filter(this DatabaseProvider provider, string? sql) => sql is null || provider == DatabaseProvider.PostgreSql
        ? sql
        : System.Text.RegularExpressions.Regex.Replace(sql, "\"([^\"]+)\"", "[$1]").Replace("= false", "= 0").Replace("= true", "= 1");
}
