using Microsoft.EntityFrameworkCore;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.Persistence.Providers;

public sealed class SqlServerCatalogDbContext(DbContextOptions<SqlServerCatalogDbContext> options) : CatalogDbContext(options);
