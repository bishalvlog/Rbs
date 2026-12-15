using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

public class Order : AuditableEntity, IOutletOwned, IConcurrencyVersioned
{
    public int OrderId { get; set; }
    public int OutletId { get; set; }
    public string OrderNo { get; set; } = "";
    /// <summary>Business date (outlet local) the OrderNo sequence belongs to; OrderNo is unique per outlet per day.</summary>
    public DateOnly BusinessDate { get; set; }
    public OrderType OrderType { get; set; }
    public int? TableId { get; set; }
    public int? CustomerId { get; set; }
    public int? WaiterId { get; set; }
    public int ShiftId { get; set; }
    public int? ReservationId { get; set; }
    public byte GuestCount { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Open;
    public DateTime OrderedAt { get; set; }
    public string? Notes { get; set; }
    /// <summary>Set when a waiter taps "Request bill".</summary>
    public DateTime? BillRequestedAt { get; set; }
    /// <summary>Client-generated id so an order opened offline is created once when replayed (gap I12).</summary>
    public Guid? ClientId { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public DiningTable? Table { get; set; }
    public Customer? Customer { get; set; }
    public Staff? Waiter { get; set; }
    public List<OrderItem> Items { get; set; } = [];
    public List<Kot> Kots { get; set; } = [];
    public List<Bill> Bills { get; set; } = [];

    /// <summary>Bumps UpdatedAt so the rowversion changes whenever the order or its lines change (NFR-INT-02).</summary>
    public void Touch(DateTime utcNow) => UpdatedAt = utcNow;
}

public class Kot : AuditableEntity
{
    public int KotId { get; set; }
    public int OrderId { get; set; }
    public int OutletId { get; set; }
    public string KotNo { get; set; } = "";
    public DateOnly BusinessDate { get; set; }
    public int KitchenStationId { get; set; }
    public KotStatus Status { get; set; } = KotStatus.New;
    /// <summary>True for a cancellation KOT printed when sent items are voided (FR-ORD-06).</summary>
    public bool IsCancellation { get; set; }
    public DateTime? PrintedAt { get; set; }
    public int CreatedByUserId { get; set; }
    public Order? Order { get; set; }
    public KitchenStation? KitchenStation { get; set; }
    public User? CreatedByUser { get; set; }
    public List<OrderItem> Items { get; set; } = [];
    public List<OrderItem> VoidedItems { get; set; } = [];
}

public class OrderItem : AuditableEntity
{
    public int OrderItemId { get; set; }
    public int OrderId { get; set; }
    public int MenuItemId { get; set; }
    public int? KotId { get; set; }
    /// <summary>Cancellation KOT that announced the void of this line.</summary>
    public int? VoidKotId { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Price snapshot at order time (FR-MNU-04).</summary>
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
    public string? SpecialInstructions { get; set; }
    public OrderItemStatus Status { get; set; } = OrderItemStatus.Pending;
    public string? VoidReason { get; set; }
    public int? VoidedByUserId { get; set; }
    /// <summary>Client line id; makes replayed offline adds idempotent.</summary>
    public Guid? ClientLineId { get; set; }
    public Order? Order { get; set; }
    public MenuItem? MenuItem { get; set; }
    public Kot? Kot { get; set; }
}
