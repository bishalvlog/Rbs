using Microsoft.EntityFrameworkCore;

namespace Rbs.Infrastructure.Persistence.Providers;

public sealed class SqlServerRbsDbContext(DbContextOptions<SqlServerRbsDbContext> options) : RbsDbContext(options);
