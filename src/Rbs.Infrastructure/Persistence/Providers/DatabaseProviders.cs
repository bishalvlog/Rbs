using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Rbs.Infrastructure.Persistence.Providers;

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
   
    public static string? Filter(this DatabaseProvider provider, string? sql) => sql is null || provider == DatabaseProvider.PostgreSql
        ? sql
        : Regex.Replace(sql, "\"([^\"]+)\"", "[$1]").Replace("= false", "= 0").Replace("= true", "= 1");
}
