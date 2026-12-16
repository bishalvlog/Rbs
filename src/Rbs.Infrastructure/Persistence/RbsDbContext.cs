using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Rbs.Application.Abstractions;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;
using Rbs.Infrastructure.Persistence.Providers;

namespace Rbs.Infrastructure.Persistence;

public class RbsDbContext(DbContextOptions options) : DbContext(options), IRbsDbContext
{
    public DbSet<Outlet> Outlets => Set<Outlet>();
    public DbSet<OutletSettings> OutletSettings => Set<OutletSettings>();
    public DbSet<OutletImage> OutletImages => Set<OutletImage>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<OverrideToken> OverrideTokens => Set<OverrideToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ErrorLog> ErrorLogs => Set<ErrorLog>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<ShiftTotal> ShiftTotals => Set<ShiftTotal>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<DiningTable> Tables => Set<DiningTable>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<MenuCategory> MenuCategories => Set<MenuCategory>();
    public DbSet<Tax> Taxes => Set<Tax>();
    public DbSet<KitchenStation> KitchenStations => Set<KitchenStation>();
    public DbSet<Printer> Printers => Set<Printer>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Kot> Kots => Set<Kot>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Discount> Discounts => Set<Discount>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<BillItem> BillItems => Set<BillItem>();
    public DbSet<BillTax> BillTaxes => Set<BillTax>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<CreditNoteItem> CreditNoteItems => Set<CreditNoteItem>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<StockTransaction> StockTransactions => Set<StockTransaction>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderItem> PurchaseOrderItems => Set<PurchaseOrderItem>();
    public DbSet<NavMenu> NavMenus => Set<NavMenu>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<DiscountMenuItem> DiscountMenuItems => Set<DiscountMenuItem>();
    public DbSet<DiscountCategory> DiscountCategories => Set<DiscountCategory>();

    private DatabaseProvider Provider => DatabaseProviders.Of(this);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => base.SaveChangesAsync(ct);

    public void SetOriginalRowVersion<T>(T entity, byte[] rowVersion) where T : class =>
        Entry(entity).Property(nameof(IConcurrencyVersioned.RowVersion)).OriginalValue = rowVersion;

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<decimal>().HavePrecision(18, 2);   // money (NFR-INT-03)
        builder.Properties<decimal?>().HavePrecision(18, 2);
        builder.Properties<DateTime>().HaveColumnType(Provider == DatabaseProvider.SqlServer ? "datetime2" : "timestamp without time zone");
        builder.Properties<string>().HaveMaxLength(200);
        // SQL Server compares text case-insensitively by default and the app relies on it (logins, unique names, searches);
        // citext gives PostgreSQL the same behaviour. Lengths stay enforced by the request validators.
        if (Provider == DatabaseProvider.PostgreSql) builder.Properties<string>().HaveColumnType("citext");
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Provider == DatabaseProvider.PostgreSql) b.HasPostgresExtension("citext");
        b.ApplyConfigurationsFromAssembly(typeof(RbsDbContext).Assembly);

        foreach (var entity in b.Model.GetEntityTypes())
        {
            // no cascading deletes unless a configuration asks for it explicitly: business rows are soft-deleted
            foreach (var fk in entity.GetForeignKeys().Where(f => f.DeleteBehavior == DeleteBehavior.Cascade && !f.IsOwnership))
                if (((IConventionForeignKey)fk).GetDeleteBehaviorConfigurationSource() != ConfigurationSource.Explicit)
                    fk.DeleteBehavior = DeleteBehavior.Restrict;

            if (typeof(AuditableEntity).IsAssignableFrom(entity.ClrType))
            {
                var p = Expression.Parameter(entity.ClrType, "e");
                var filter = Expression.Lambda(Expression.Not(Expression.Property(p, nameof(AuditableEntity.IsDeleted))), p);
                b.Entity(entity.ClrType).HasQueryFilter(filter);
            }
            // PostgreSQL has no rowversion type, so on every engine the token is a plain 16-byte value that
            // AuditInterceptor renews on every save
            if (typeof(IConcurrencyVersioned).IsAssignableFrom(entity.ClrType))
                b.Entity(entity.ClrType).Property(nameof(IConcurrencyVersioned.RowVersion)).IsConcurrencyToken().HasMaxLength(16);

            foreach (var index in entity.GetIndexes())
                index.SetFilter(Provider.Filter(index.GetFilter()));
        }
    }
}
