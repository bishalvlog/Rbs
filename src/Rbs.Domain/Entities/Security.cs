using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

public class Outlet : AuditableEntity
{
    public int OutletId { get; set; }
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? PanVatNo { get; set; }
    public decimal VatRate { get; set; } = 13.00m;
    public decimal ServiceChargeRate { get; set; } = 10.00m;
    public string CurrencyCode { get; set; } = "NPR";
    public bool IsActive { get; set; } = true;
    public OutletSettings? Settings { get; set; }
}

/// <summary>Per-outlet settings that the original schema had no place for (gap I8). One row per outlet.</summary>
public class OutletSettings : AuditableEntity
{
    public int OutletId { get; set; }
    public string? ReceiptHeader { get; set; }
    public string? ReceiptFooter { get; set; }
    /// <summary>Discounts above this percentage of the subtotal need discount.approve (FR-BIL-05).</summary>
    public decimal DiscountApprovalLimitPct { get; set; } = 10m;
    public int ReservationSlotMinutes { get; set; } = 120;
    public int NoShowAfterMinutes { get; set; } = 30;
    /// <summary>Loyalty points earned per NPR 100 of a paid bill (FR-CUS-02).</summary>
    public decimal LoyaltyPointsPer100 { get; set; } = 1m;
    /// <summary>NPR value of one loyalty point when redeemed.</summary>
    public decimal LoyaltyPointValue { get; set; } = 1m;
    public int KotAmberMinutes { get; set; } = 10;
    public int KotRedMinutes { get; set; } = 20;
    /// <summary>Sidebar menu and reports-list layout as JSON (null = app defaults). Presentational only, never permissions.</summary>
    public string? LayoutJson { get; set; }
    public Outlet? Outlet { get; set; }
}

/// <summary>
/// An outlet's logo or banner, stored in the tenant database so every API instance serves it without shared disk.
/// Kept out of OutletSettings so reading settings never loads the picture bytes; replacing one overwrites the row.
/// </summary>
public class OutletImage
{
    public int OutletId { get; set; }
    public OutletImageKind Kind { get; set; }
    public string ContentType { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public DateTime UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }
}

public class Role : AuditableEntity
{
    public int RoleId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>The built-in Admin role: holds every permission, including ones added later, and cannot be edited or deleted.</summary>
    public bool IsSuperAdmin { get; set; }
    public List<RolePermission> RolePermissions { get; set; } = [];
}

public class Permission
{
    public int PermissionId { get; set; }
    public string Code { get; set; } = "";
    public string? Description { get; set; }
}

public class RolePermission
{
    public int RoleId { get; set; }
    public int PermissionId { get; set; }
    public Role? Role { get; set; }
    public Permission? Permission { get; set; }
}

public class Staff : AuditableEntity, IOutletOwned
{
    public int StaffId { get; set; }
    public int OutletId { get; set; }
    public string FullName { get; set; } = "";
    public string? Designation { get; set; }
    public string? Phone { get; set; }
    public DateOnly? JoinDate { get; set; }
    public bool IsActive { get; set; } = true;
    public User? User { get; set; }
}

/// <summary>
/// The single user table (gap I2): passwords and PINs are hashed with ASP.NET Core Identity's PasswordHasher (PBKDF2),
/// and lockout lives only in these columns.
/// </summary>
public class User : AuditableEntity, IOutletOwned
{
    public int UserId { get; set; }
    public int OutletId { get; set; }
    public int RoleId { get; set; }
    public int? StaffId { get; set; }
    public string Username { get; set; } = "";
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    /// <summary>Manager override / quick-switch PIN (gap I1).</summary>
    public string? PinHash { get; set; }
    public int PinFailedCount { get; set; }
    public DateTime? PinLockoutEnd { get; set; }
    public Role? Role { get; set; }
    public Staff? Staff { get; set; }
    public Outlet? Outlet { get; set; }

    public string DisplayName => Staff?.FullName ?? Username;
}

/// <summary>Stored refresh tokens so a session can be revoked (gap I3).</summary>
public class RefreshToken
{
    public long RefreshTokenId { get; set; }
    public int UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByHash { get; set; }
    public string? Device { get; set; }
    public User? User { get; set; }
}

/// <summary>Short-lived, one-action manager override token issued by POST /auth/verify-pin (FR-AUTH-05, gap I1).</summary>
public class OverrideToken
{
    public long OverrideTokenId { get; set; }
    public string TokenHash { get; set; } = "";
    public int ApproverUserId { get; set; }
    public int RequestedByUserId { get; set; }
    public string PermissionCode { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

/// <summary>Append-only audit trail (FR-ADM-02/03, NFR-SEC-06).</summary>
public class AuditLog
{
    public long AuditLogId { get; set; }
    public int? UserId { get; set; }
    /// <summary>Manager whose PIN override authorised the action, if any.</summary>
    public int? ApprovedByUserId { get; set; }
    public int? OutletId { get; set; }
    public string Action { get; set; } = "";
    public string EntityName { get; set; } = "";
    public string? EntityId { get; set; }
    public string? OldValues { get; set; }
    public string? NewValues { get; set; }
    public string? IpAddress { get; set; }
    public DateTime Timestamp { get; set; }
}

/// <summary>Gap-free document numbering (gap C2): one row per outlet, sequence key and period, locked with UPDLOCK.</summary>
public class DocumentSequence
{
    public int OutletId { get; set; }
    /// <summary>INV (invoice), CN (credit note), PO, ORD (order), KOT.</summary>
    public string SequenceKey { get; set; } = "";
    /// <summary>Fiscal year (e.g. 2083/84) or business date (yyyyMMdd) depending on the key.</summary>
    public string Period { get; set; } = "";
    public int LastNo { get; set; }
}
