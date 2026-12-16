using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

/// <summary>
/// Customers are shared across outlets (gap I9). A bill never needs one. Only members (<see cref="IsMember"/>, opted in)
/// earn and redeem loyalty points; other records exist only where a feature needs a name (reservations, credit).
/// </summary>
public class Customer : AuditableEntity
{
    public int CustomerId { get; set; }
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string? Email { get; set; }
    public string? PanNo { get; set; }
    public string? Address { get; set; }
    /// <summary>Cached balance; always equals the sum of LoyaltyTransactions (gap I11).</summary>
    public int LoyaltyPoints { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    /// <summary>The customer chose to join the loyalty programme.</summary>
    public bool IsMember { get; set; }
    public DateTime? MemberSince { get; set; }
}

/// <summary>Loyalty points history (gap I11): one row per change, never edited. CreatedBy is the staff user.</summary>
public class LoyaltyTransaction
{
    public long LoyaltyTransactionId { get; set; }
    public int CustomerId { get; set; }
    public int? BillId { get; set; }
    public LoyaltyTxnType Type { get; set; }
    public int Points { get; set; }
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int? CreatedBy { get; set; }
}

public class DiningTable : AuditableEntity, IOutletOwned
{
    public int TableId { get; set; }
    public int OutletId { get; set; }
    public string TableNo { get; set; } = "";
    public string Area { get; set; } = "";
    public byte Capacity { get; set; }
    public TableStatus Status { get; set; } = TableStatus.Available;
    /// <summary>Position of the tile on the floor plan grid (frontend "position").</summary>
    public int SortOrder { get; set; }
    public DateTime? StatusChangedAt { get; set; }
}

public class Reservation : AuditableEntity, IOutletOwned
{
    public int ReservationId { get; set; }
    public int OutletId { get; set; }
    public int CustomerId { get; set; }
    public int? TableId { get; set; }
    public DateTime ReservedFor { get; set; }
    public byte PartySize { get; set; }
    public ReservationStatus Status { get; set; } = ReservationStatus.Booked;
    public decimal AdvanceAmount { get; set; }
    public string? Notes { get; set; }
    public Customer? Customer { get; set; }
    public DiningTable? Table { get; set; }
}
