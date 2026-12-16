using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Rbs.Domain.Entities;

namespace Rbs.Application.Abstractions;

/// <summary>Data access seen by the use cases. Implemented by RbsDbContext in Infrastructure.</summary>
public interface IRbsDbContext
{
    DbSet<Outlet> Outlets { get; }
    DbSet<OutletSettings> OutletSettings { get; }
    DbSet<OutletImage> OutletImages { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<Staff> Staff { get; }
    DbSet<User> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<OverrideToken> OverrideTokens { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<ErrorLog> ErrorLogs { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<Shift> Shifts { get; }
    DbSet<ShiftTotal> ShiftTotals { get; }
    DbSet<Customer> Customers { get; }
    DbSet<LoyaltyTransaction> LoyaltyTransactions { get; }
    DbSet<DiningTable> Tables { get; }
    DbSet<Reservation> Reservations { get; }
    DbSet<MenuCategory> MenuCategories { get; }
    DbSet<Tax> Taxes { get; }
    DbSet<KitchenStation> KitchenStations { get; }
    DbSet<Printer> Printers { get; }
    DbSet<MenuItem> MenuItems { get; }
    DbSet<Recipe> Recipes { get; }
    DbSet<Order> Orders { get; }
    DbSet<Kot> Kots { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<Discount> Discounts { get; }
    DbSet<Bill> Bills { get; }
    DbSet<BillItem> BillItems { get; }
    DbSet<BillTax> BillTaxes { get; }
    DbSet<Payment> Payments { get; }
    DbSet<CreditNote> CreditNotes { get; }
    DbSet<CreditNoteItem> CreditNoteItems { get; }
    DbSet<InventoryItem> InventoryItems { get; }
    DbSet<StockTransaction> StockTransactions { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderItem> PurchaseOrderItems { get; }
    DbSet<NavMenu> NavMenus { get; }
    DbSet<SystemSetting> SystemSettings { get; }
    DbSet<DiscountMenuItem> DiscountMenuItems { get; }
    DbSet<DiscountCategory> DiscountCategories { get; }

    /// <summary>Any entity set; used by the generic CRUD services.</summary>
    DbSet<TEntity> Set<TEntity>() where TEntity : class;

    DatabaseFacade Database { get; }

    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>Sets the concurrency token the client last saw, so a stale write raises a 409 (NFR-INT-02).</summary>
    void SetOriginalRowVersion<T>(T entity, byte[] rowVersion) where T : class;
}
