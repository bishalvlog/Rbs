using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rbs.Domain.Entities;

namespace Rbs.Infrastructure.Persistence;

internal static class Cfg
{
    public const string NotDeleted = "\"IsDeleted\" = false";

    public static PropertyBuilder<T> Varchar<T>(this PropertyBuilder<T> p, int len) => p.HasMaxLength(len).IsUnicode(false);

    /// <summary>A short list of codes stored as one JSON text column.</summary>
    public static PropertyBuilder<List<string>> JsonList(this PropertyBuilder<List<string>> p) => p.HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
            new ValueComparer<List<string>>((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)), v => v.ToList()))
        .HasMaxLength(1000);
}

internal sealed class OutletCfg : IEntityTypeConfiguration<Outlet>
{
    public void Configure(EntityTypeBuilder<Outlet> e)
    {
        e.Property(x => x.Name).HasMaxLength(150);
        e.Property(x => x.Address).HasMaxLength(250);
        e.Property(x => x.Phone).Varchar(20);
        e.Property(x => x.PanVatNo).Varchar(20);
        e.Property(x => x.VatRate).HasPrecision(5, 2).HasDefaultValue(13.00m);
        e.Property(x => x.ServiceChargeRate).HasPrecision(5, 2).HasDefaultValue(10.00m);
        e.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsUnicode(false).HasDefaultValue("NPR");
        e.HasOne(x => x.Settings).WithOne(s => s.Outlet).HasForeignKey<OutletSettings>(s => s.OutletId);
    }
}

internal sealed class OutletSettingsCfg : IEntityTypeConfiguration<OutletSettings>
{
    public void Configure(EntityTypeBuilder<OutletSettings> e)
    {
        e.HasKey(x => x.OutletId);
        e.Property(x => x.OutletId).ValueGeneratedNever();
        e.Property(x => x.ReceiptHeader).HasMaxLength(500);
        e.Property(x => x.ReceiptFooter).HasMaxLength(500);
        e.Property(x => x.DiscountApprovalLimitPct).HasPrecision(5, 2);
        e.Property(x => x.LoyaltyPointsPer100).HasPrecision(5, 2);
        e.Property(x => x.LoyaltyPointValue).HasPrecision(18, 2);
        e.Property(x => x.LayoutJson).HasMaxLength(-1); // unbounded JSON: nvarchar(max) / citext
    }
}

internal sealed class OutletImageCfg : IEntityTypeConfiguration<OutletImage>
{
    public void Configure(EntityTypeBuilder<OutletImage> e)
    {
        e.HasKey(x => new { x.OutletId, x.Kind });
        e.Property(x => x.ContentType).Varchar(50);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class RoleCfg : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> e)
    {
        e.Property(x => x.Name).HasMaxLength(50);
        // deleted roles are soft-deleted, so their names can be reused
        e.HasIndex(x => x.Name).IsUnique().HasFilter(Cfg.NotDeleted);
    }
}

internal sealed class PermissionCfg : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> e)
    {
        e.Property(x => x.Code).Varchar(100);
        e.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class RolePermissionCfg : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> e)
    {
        e.HasKey(x => new { x.RoleId, x.PermissionId });
        e.HasOne(x => x.Role).WithMany(r => r.RolePermissions).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionId);
    }
}

internal sealed class StaffCfg : IEntityTypeConfiguration<Staff>
{
    public void Configure(EntityTypeBuilder<Staff> e)
    {
        e.Property(x => x.FullName).HasMaxLength(150);
        e.Property(x => x.Designation).HasMaxLength(50);
        e.Property(x => x.Phone).Varchar(20);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class UserCfg : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> e)
    {
        e.Property(x => x.Username).HasMaxLength(50);
        e.HasIndex(x => x.Username).IsUnique();
        e.Property(x => x.Email).HasMaxLength(150);
        e.Property(x => x.PasswordHash).HasMaxLength(256);
        e.Property(x => x.PinHash).HasMaxLength(256);
        e.HasIndex(x => x.StaffId).IsUnique().HasFilter("\"StaffId\" IS NOT NULL");
        e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId);
        e.HasOne(x => x.Staff).WithOne(s => s.User).HasForeignKey<User>(x => x.StaffId);
        e.HasOne(x => x.Outlet).WithMany().HasForeignKey(x => x.OutletId);
        e.Ignore(x => x.DisplayName);
    }
}

internal sealed class RefreshTokenCfg : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> e)
    {
        e.Property(x => x.TokenHash).Varchar(64);
        e.Property(x => x.ReplacedByHash).Varchar(64);
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.HasIndex(x => new { x.UserId, x.RevokedAt });
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class OverrideTokenCfg : IEntityTypeConfiguration<OverrideToken>
{
    public void Configure(EntityTypeBuilder<OverrideToken> e)
    {
        e.Property(x => x.TokenHash).Varchar(64);
        e.Property(x => x.PermissionCode).Varchar(100);
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ApproverUserId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedByUserId);
    }
}

internal sealed class AuditLogCfg : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> e)
    {
        e.Property(x => x.Action).Varchar(50);
        e.Property(x => x.EntityName).Varchar(100);
        e.Property(x => x.EntityId).Varchar(50);
        e.Property(x => x.OldValues).HasMaxLength(-1);
        e.Property(x => x.NewValues).HasMaxLength(-1);
        e.Property(x => x.IpAddress).Varchar(45);
        e.ToTable(t => t.HasTrigger("TR_AuditLogs_AppendOnly"));
        e.HasIndex(x => x.Timestamp);
        e.HasIndex(x => new { x.EntityName, x.EntityId });
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class ErrorLogCfg : IEntityTypeConfiguration<ErrorLog>
{
    public const string Trigger = "TR_ErrorLogs_Protect";

    public void Configure(EntityTypeBuilder<ErrorLog> e)
    {
        e.Property(x => x.ReferenceId).Varchar(10);
        e.Property(x => x.CorrelationId).Varchar(64);
        e.Property(x => x.ErrorCode).Varchar(50);
        e.Property(x => x.Fingerprint).Varchar(16);
        e.Property(x => x.UserMessage).HasMaxLength(500);
        e.Property(x => x.ErrorMessage).HasMaxLength(-1);
        e.Property(x => x.ExceptionType).Varchar(300);
        e.Property(x => x.InnerException).HasMaxLength(-1);
        e.Property(x => x.StackTrace).HasMaxLength(-1);
        e.Property(x => x.Module).Varchar(50);
        e.Property(x => x.ClassName).Varchar(200);
        e.Property(x => x.MethodName).Varchar(200);
        e.Property(x => x.PageUrl).HasMaxLength(500);
        e.Property(x => x.HttpMethod).Varchar(10);
        e.Property(x => x.Endpoint).Varchar(300);
        e.Property(x => x.QueryParams).HasMaxLength(2000);
        e.Property(x => x.RequestBody).HasMaxLength(-1);
        e.Property(x => x.UserRole).HasMaxLength(100);
        e.Property(x => x.IpAddress).Varchar(45);
        e.Property(x => x.UserAgent).HasMaxLength(500);
        e.Property(x => x.Environment).Varchar(30);
        e.Property(x => x.AppVersion).Varchar(50);
        e.Property(x => x.Status).HasDefaultValue(Rbs.Domain.Enums.ErrorStatus.New).HasSentinel((Rbs.Domain.Enums.ErrorStatus)0);
        e.Property(x => x.ResolutionNote).HasMaxLength(1000);
        // only the resolution columns may change and only old rows may be deleted (docs/specs/error-logging.md AC27, AC32)
        e.ToTable(t => t.HasTrigger(Trigger));
        e.HasIndex(x => x.ReferenceId).IsUnique();
        e.HasIndex(x => x.CreatedAt);
        e.HasIndex(x => new { x.ErrorType, x.CreatedAt });
        e.HasIndex(x => new { x.Severity, x.CreatedAt });
        e.HasIndex(x => new { x.Status, x.CreatedAt });
        e.HasIndex(x => x.CorrelationId);
        e.HasIndex(x => x.Module);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ResolvedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DocumentSequenceCfg : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> e)
    {
        e.HasKey(x => new { x.OutletId, x.SequenceKey, x.Period });
        e.Property(x => x.SequenceKey).Varchar(10);
        e.Property(x => x.Period).Varchar(10);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class ShiftCfg : IEntityTypeConfiguration<Shift>
{
    public void Configure(EntityTypeBuilder<Shift> e)
    {
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ClosedByUserId);
        e.Property(x => x.ZReportSnapshot).HasMaxLength(-1);
        e.HasIndex(x => new { x.OutletId, x.Status });
        e.HasIndex(x => x.UserId).IsUnique().HasFilter("\"Status\" = 1").HasDatabaseName("UX_Shifts_OneOpenPerUser");
    }
}

internal sealed class ShiftTotalCfg : IEntityTypeConfiguration<ShiftTotal>
{
    public void Configure(EntityTypeBuilder<ShiftTotal> e)
    {
        e.HasKey(x => new { x.ShiftId, x.Method });
        e.HasOne<Shift>().WithMany(s => s.Totals).HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CustomerCfg : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> e)
    {
        e.Property(x => x.FullName).HasMaxLength(150);
        e.Property(x => x.Phone).Varchar(20);
        e.HasIndex(x => x.Phone).IsUnique();
        e.HasIndex(x => x.FullName);
        e.Property(x => x.Email).HasMaxLength(150);
        e.Property(x => x.PanNo).Varchar(20);
        e.Property(x => x.Address).HasMaxLength(250);
    }
}

internal sealed class LoyaltyTransactionCfg : IEntityTypeConfiguration<LoyaltyTransaction>
{
    public void Configure(EntityTypeBuilder<LoyaltyTransaction> e)
    {
        e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId);
        e.HasIndex(x => new { x.CustomerId, x.CreatedAt });
    }
}

internal sealed class TableCfg : IEntityTypeConfiguration<DiningTable>
{
    public void Configure(EntityTypeBuilder<DiningTable> e)
    {
        e.ToTable("Tables");
        e.HasKey(x => x.TableId);
        e.Property(x => x.TableNo).Varchar(10);
        e.Property(x => x.Area).HasMaxLength(50);
        e.HasIndex(x => new { x.OutletId, x.TableNo }).IsUnique().HasFilter(Cfg.NotDeleted);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class ReservationCfg : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> e)
    {
        e.Property(x => x.Notes).HasMaxLength(300);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne(x => x.Table).WithMany().HasForeignKey(x => x.TableId);
        e.HasIndex(x => new { x.OutletId, x.ReservedFor });
        e.HasIndex(x => new { x.TableId, x.ReservedFor });
    }
}

internal sealed class MenuCategoryCfg : IEntityTypeConfiguration<MenuCategory>
{
    public void Configure(EntityTypeBuilder<MenuCategory> e)
    {
        e.HasKey(x => x.CategoryId);
        e.Property(x => x.Name).HasMaxLength(100);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.ParentCategory).WithMany().HasForeignKey(x => x.ParentCategoryId);
    }
}

internal sealed class TaxCfg : IEntityTypeConfiguration<Tax>
{
    public void Configure(EntityTypeBuilder<Tax> e)
    {
        e.Property(x => x.Name).HasMaxLength(50);
        e.Property(x => x.Rate).HasPrecision(5, 2);
    }
}

internal sealed class KitchenStationCfg : IEntityTypeConfiguration<KitchenStation>
{
    public void Configure(EntityTypeBuilder<KitchenStation> e)
    {
        e.Property(x => x.Code).Varchar(30);
        e.Property(x => x.Name).HasMaxLength(50);
        e.HasIndex(x => new { x.OutletId, x.Code }).IsUnique().HasFilter(Cfg.NotDeleted);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class PrinterCfg : IEntityTypeConfiguration<Printer>
{
    public void Configure(EntityTypeBuilder<Printer> e)
    {
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Address).Varchar(100);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.KitchenStation).WithMany().HasForeignKey(x => x.KitchenStationId);
    }
}

internal sealed class MenuItemCfg : IEntityTypeConfiguration<MenuItem>
{
    public void Configure(EntityTypeBuilder<MenuItem> e)
    {
        e.Property(x => x.Code).Varchar(20);
        e.HasIndex(x => x.Code).IsUnique().HasFilter(Cfg.NotDeleted);
        e.Property(x => x.Name).HasMaxLength(150);
        e.Property(x => x.Description).HasMaxLength(500);
        e.Property(x => x.ImageUrl).HasMaxLength(300);
        e.HasOne(x => x.Category).WithMany(c => c.Items).HasForeignKey(x => x.CategoryId);
        e.HasOne(x => x.Tax).WithMany().HasForeignKey(x => x.TaxId);
        e.HasOne(x => x.KitchenStation).WithMany().HasForeignKey(x => x.KitchenStationId);
    }
}

internal sealed class RecipeCfg : IEntityTypeConfiguration<Recipe>
{
    public void Configure(EntityTypeBuilder<Recipe> e)
    {
        e.HasKey(x => new { x.MenuItemId, x.InventoryItemId });
        e.Property(x => x.QuantityPerServing).HasPrecision(18, 3);
        e.HasOne(x => x.MenuItem).WithMany(m => m.Recipes).HasForeignKey(x => x.MenuItemId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.InventoryItem).WithMany().HasForeignKey(x => x.InventoryItemId);
    }
}

internal sealed class OrderCfg : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> e)
    {
        e.Property(x => x.OrderNo).Varchar(20);
        e.Property(x => x.Notes).HasMaxLength(300);
        e.HasIndex(x => new { x.OutletId, x.BusinessDate, x.OrderNo }).IsUnique();
        e.HasIndex(x => new { x.OutletId, x.Status });
        e.HasIndex(x => x.OrderedAt);
        e.HasIndex(x => x.ClientId).IsUnique().HasFilter("\"ClientId\" IS NOT NULL");
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Table).WithMany().HasForeignKey(x => x.TableId);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne(x => x.Waiter).WithMany().HasForeignKey(x => x.WaiterId);
        e.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId);
        e.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId);
    }
}

internal sealed class KotCfg : IEntityTypeConfiguration<Kot>
{
    public void Configure(EntityTypeBuilder<Kot> e)
    {
        e.Property(x => x.KotNo).Varchar(20);
        e.HasIndex(x => new { x.OutletId, x.BusinessDate, x.KotNo }).IsUnique();
        e.HasIndex(x => new { x.OutletId, x.Status, x.CreatedAt });
        e.HasOne(x => x.Order).WithMany(o => o.Kots).HasForeignKey(x => x.OrderId);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.KitchenStation).WithMany().HasForeignKey(x => x.KitchenStationId);
        e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId);
    }
}

internal sealed class OrderItemCfg : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> e)
    {
        e.Property(x => x.Quantity).HasPrecision(9, 2);
        e.Property(x => x.SpecialInstructions).HasMaxLength(200);
        e.Property(x => x.VoidReason).HasMaxLength(200);
        e.HasOne(x => x.Order).WithMany(o => o.Items).HasForeignKey(x => x.OrderId);
        e.HasOne(x => x.MenuItem).WithMany().HasForeignKey(x => x.MenuItemId);
        e.HasOne(x => x.Kot).WithMany(k => k.Items).HasForeignKey(x => x.KotId);
        e.HasOne<Kot>().WithMany(k => k.VoidedItems).HasForeignKey(x => x.VoidKotId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.VoidedByUserId);
        e.HasIndex(x => new { x.OrderId, x.ClientLineId }).IsUnique().HasFilter("\"ClientLineId\" IS NOT NULL");
    }
}

internal sealed class DiscountCfg : IEntityTypeConfiguration<Discount>
{
    public void Configure(EntityTypeBuilder<Discount> e)
    {
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Code).Varchar(30);
        e.HasIndex(x => x.Code).IsUnique().HasFilter("\"Code\" IS NOT NULL AND \"IsDeleted\" = false");
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasMany(x => x.MenuItems).WithOne().HasForeignKey(x => x.DiscountId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.Categories).WithOne().HasForeignKey(x => x.DiscountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DiscountMenuItemCfg : IEntityTypeConfiguration<DiscountMenuItem>
{
    public void Configure(EntityTypeBuilder<DiscountMenuItem> e)
    {
        e.HasKey(x => new { x.DiscountId, x.MenuItemId });
        e.HasOne<MenuItem>().WithMany().HasForeignKey(x => x.MenuItemId);
    }
}

internal sealed class DiscountCategoryCfg : IEntityTypeConfiguration<DiscountCategory>
{
    public void Configure(EntityTypeBuilder<DiscountCategory> e)
    {
        e.HasKey(x => new { x.DiscountId, x.CategoryId });
        e.HasOne<MenuCategory>().WithMany().HasForeignKey(x => x.CategoryId);
    }
}

internal sealed class NavMenuCfg : IEntityTypeConfiguration<NavMenu>
{
    public void Configure(EntityTypeBuilder<NavMenu> e)
    {
        e.Property(x => x.Key).Varchar(50);
        e.HasIndex(x => x.Key).IsUnique().HasFilter(Cfg.NotDeleted);
        e.Property(x => x.Title).HasMaxLength(100);
        e.Property(x => x.Route).Varchar(200);
        e.Property(x => x.Icon).Varchar(50);
        e.Property(x => x.ViewPermissions).JsonList();
        e.Property(x => x.AddPermissions).JsonList();
        e.Property(x => x.EditPermissions).JsonList();
        e.Property(x => x.DeletePermissions).JsonList();
        e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId);
    }
}

internal sealed class SystemSettingCfg : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> e)
    {
        e.Property(x => x.Key).Varchar(100);
        e.Property(x => x.Value).HasMaxLength(500);
        // one global value and at most one override per outlet (NULLs never collide in a unique index, hence two filters)
        e.HasIndex(x => x.Key).IsUnique().HasFilter("\"OutletId\" IS NULL AND \"IsDeleted\" = false").HasDatabaseName("UX_SystemSettings_Global");
        e.HasIndex(x => new { x.Key, x.OutletId }).IsUnique().HasFilter("\"OutletId\" IS NOT NULL AND \"IsDeleted\" = false")
            .HasDatabaseName("UX_SystemSettings_Outlet");
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class BillCfg : IEntityTypeConfiguration<Bill>
{
    public void Configure(EntityTypeBuilder<Bill> e)
    {
        e.Property(x => x.InvoiceNo).Varchar(30);
        e.Property(x => x.FiscalYear).Varchar(9);
        e.Property(x => x.BuyerPan).Varchar(20);
        e.Property(x => x.BuyerName).HasMaxLength(150);
        e.Property(x => x.VoidReason).HasMaxLength(200);
        // gap C1: invoice numbers are unique per outlet and fiscal year
        e.HasIndex(x => new { x.OutletId, x.FiscalYear, x.InvoiceNo }).IsUnique();
        e.HasIndex(x => new { x.OutletId, x.BillDate });
        e.HasIndex(x => x.OrderId);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Order).WithMany(o => o.Bills).HasForeignKey(x => x.OrderId);
        e.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne(x => x.Discount).WithMany().HasForeignKey(x => x.DiscountId);
        e.HasOne(x => x.Cashier).WithMany().HasForeignKey(x => x.CashierUserId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.VoidedByUserId);
        e.Ignore(x => x.Balance);
    }
}

internal sealed class BillItemCfg : IEntityTypeConfiguration<BillItem>
{
    public void Configure(EntityTypeBuilder<BillItem> e)
    {
        e.Property(x => x.Quantity).HasPrecision(9, 2);
        e.HasOne(x => x.Bill).WithMany(b => b.Items).HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.OrderItem).WithMany().HasForeignKey(x => x.OrderItemId);
        e.HasOne<Discount>().WithMany().HasForeignKey(x => x.DiscountId);
        e.HasOne<Tax>().WithMany().HasForeignKey(x => x.TaxId);
    }
}

internal sealed class BillTaxCfg : IEntityTypeConfiguration<BillTax>
{
    public void Configure(EntityTypeBuilder<BillTax> e)
    {
        e.HasKey(x => new { x.BillId, x.TaxId });
        e.HasOne<Bill>().WithMany(b => b.Taxes).HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Tax).WithMany().HasForeignKey(x => x.TaxId);
    }
}

internal sealed class PaymentCfg : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> e)
    {
        e.Property(x => x.ReferenceNo).Varchar(50);
        e.Property(x => x.IdempotencyKey).Varchar(64);
        // gap C3: a retried payment with the same key can never be saved twice
        e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
        e.HasIndex(x => new { x.OutletId, x.PaidAt });
        e.HasIndex(x => x.ShiftId);
        e.HasIndex(x => x.CustomerId);
        e.HasIndex(x => x.ReservationId);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Bill).WithMany(b => b.Payments).HasForeignKey(x => x.BillId);
        e.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId);
        e.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId);
        e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne<CreditNote>().WithMany().HasForeignKey(x => x.CreditNoteId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.ReceivedByUserId);
    }
}

internal sealed class CreditNoteCfg : IEntityTypeConfiguration<CreditNote>
{
    public void Configure(EntityTypeBuilder<CreditNote> e)
    {
        e.Property(x => x.CreditNoteNo).Varchar(30);
        e.Property(x => x.FiscalYear).Varchar(9);
        e.Property(x => x.Reason).HasMaxLength(200);
        e.HasIndex(x => new { x.OutletId, x.FiscalYear, x.CreditNoteNo }).IsUnique();
        e.HasIndex(x => new { x.OutletId, x.CreditDate });
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Bill).WithMany(b => b.CreditNotes).HasForeignKey(x => x.BillId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.IssuedByUserId);
    }
}

internal sealed class CreditNoteItemCfg : IEntityTypeConfiguration<CreditNoteItem>
{
    public void Configure(EntityTypeBuilder<CreditNoteItem> e)
    {
        e.HasOne<CreditNote>().WithMany(c => c.Items).HasForeignKey(x => x.CreditNoteId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.BillItem).WithMany().HasForeignKey(x => x.BillItemId);
    }
}

internal sealed class InventoryItemCfg : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> e)
    {
        e.Property(x => x.Name).HasMaxLength(150);
        e.Property(x => x.Unit).Varchar(10);
        e.Property(x => x.CurrentStock).HasPrecision(18, 3);
        e.Property(x => x.ReorderLevel).HasPrecision(18, 3);
        e.HasIndex(x => new { x.OutletId, x.Name }).IsUnique().HasFilter(Cfg.NotDeleted);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.Ignore(x => x.IsLow);
    }
}

internal sealed class StockTransactionCfg : IEntityTypeConfiguration<StockTransaction>
{
    public void Configure(EntityTypeBuilder<StockTransaction> e)
    {
        e.HasKey(x => x.StockTxnId);
        e.Property(x => x.Quantity).HasPrecision(18, 3);
        e.Property(x => x.ReferenceType).Varchar(30);
        e.HasIndex(x => new { x.InventoryItemId, x.TxnDate });
        e.HasIndex(x => new { x.ReferenceType, x.ReferenceId });
        e.HasOne(x => x.InventoryItem).WithMany().HasForeignKey(x => x.InventoryItemId);
        e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
    }
}

internal sealed class SupplierCfg : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> e)
    {
        e.Property(x => x.Name).HasMaxLength(150);
        e.Property(x => x.ContactPerson).HasMaxLength(100);
        e.Property(x => x.Phone).Varchar(20);
        e.Property(x => x.Email).HasMaxLength(150);
        e.Property(x => x.PanVatNo).Varchar(20);
        e.Property(x => x.Address).HasMaxLength(250);
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
    }
}

internal sealed class PurchaseOrderCfg : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> e)
    {
        e.Property(x => x.PoNo).Varchar(20);
        e.Property(x => x.SupplierInvoiceNo).Varchar(30);
        // gap C1: PO numbers are unique per outlet
        e.HasIndex(x => new { x.OutletId, x.PoNo }).IsUnique();
        e.HasIndex(x => new { x.OutletId, x.ReceivedDate });
        e.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId);
        e.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId);
    }
}

internal sealed class PurchaseOrderItemCfg : IEntityTypeConfiguration<PurchaseOrderItem>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderItem> e)
    {
        e.HasKey(x => x.PoItemId);
        e.Property(x => x.Quantity).HasPrecision(18, 3);
        e.Property(x => x.ReceivedQuantity).HasPrecision(18, 3);
        e.HasOne<PurchaseOrder>().WithMany(p => p.Items).HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.InventoryItem).WithMany().HasForeignKey(x => x.InventoryItemId);
    }
}
