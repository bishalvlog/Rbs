using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Configuration;
using Rbs.Infrastructure.Persistence.Providers;

namespace Rbs.Infrastructure.Tenancy;

/// <summary>The tenant catalog: which clients exist and where their databases are. Runs on the Database:Provider engine.</summary>
public class CatalogDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var e = b.Entity<Tenant>();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.Code).HasMaxLength(50).IsUnicode(false);
        e.Property(x => x.Name).HasMaxLength(150);
        e.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        e.Property(x => x.ConnectionString).HasMaxLength(1000);
        e.Property(x => x.Features).HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
            new ValueComparer<List<string>>((a, c) => a!.SequenceEqual(c!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)), v => v.ToList()));
        e.Property(x => x.Settings).HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>(),
            new ValueComparer<Dictionary<string, string>>((a, c) => a!.Count == c!.Count && !a.Except(c).Any(),
                v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)), v => new Dictionary<string, string>(v)));
    }

    /// <summary>Opens the catalog on ConnectionStrings:Catalog with the engine named by Database:Provider.</summary>
    public static CatalogDbContext Create(IConfiguration config)
    {
        var cs = config.GetConnectionString("Catalog")
                 ?? throw new InvalidOperationException("ConnectionStrings:Catalog is missing (needed when Tenancy:Mode is Multi).");
        return DatabaseProviders.FromConfig(config) == DatabaseProvider.SqlServer
            ? new SqlServerCatalogDbContext(new DbContextOptionsBuilder<SqlServerCatalogDbContext>()
                .UseSqlServer(cs, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly)).Options)
            : new PostgreSqlCatalogDbContext(new DbContextOptionsBuilder<PostgreSqlCatalogDbContext>()
                .UseNpgsql(cs, sql => sql.MigrationsAssembly(DatabaseProviders.MigrationsAssembly)).Options);
    }
}
