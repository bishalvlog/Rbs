using Microsoft.EntityFrameworkCore;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.Persistence.Providers;

public sealed class PostgreSqlCatalogDbContext(DbContextOptions<PostgreSqlCatalogDbContext> options) : CatalogDbContext(options);
