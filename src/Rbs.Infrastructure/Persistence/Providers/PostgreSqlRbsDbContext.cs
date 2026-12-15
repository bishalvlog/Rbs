using Microsoft.EntityFrameworkCore;

namespace Rbs.Infrastructure.Persistence.Providers;

public sealed class PostgreSqlRbsDbContext(DbContextOptions<PostgreSqlRbsDbContext> options) : RbsDbContext(options);
