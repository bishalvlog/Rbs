using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

/// <summary>Discount schemes; OutletId NULL means every branch (gap I9).</summary>
public class Discount : AuditableEntity
{
    public int DiscountId { get; set; }
    public int? OutletId { get; set; }
    public string Name { get; set; } = "";
    public string? Code { get; set; }
    public DiscountType DiscountType { get; set; }
    public decimal Value { get; set; }
    public decimal MinBillAmount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public DateTime ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public bool RequiresApproval { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Member offer: points the member gives up to get this discount (0 = an ordinary discount). Whole-bill only.</summary>
    public int PointsCost { get; set; }

    /// <summary>Bill: the whole bill. Items: only lines whose menu item, or its category, is a target below.</summary>
    public DiscountAppliesTo AppliesTo { get; set; } = DiscountAppliesTo.Bill;
    public List<DiscountMenuItem> MenuItems { get; set; } = [];
    public List<DiscountCategory> Categories { get; set; } = [];
}

/// <summary>A menu item an item discount applies to.</summary>
public class DiscountMenuItem
{
    public int DiscountId { get; set; }
    public int MenuItemId { get; set; }
}

/// <summary>A menu category an item discount applies to (its sub-categories included).</summary>
public class DiscountCategory
{
    public int DiscountId { get; set; }
    public int CategoryId { get; set; }
}

public class Bill : AuditableEntity, IOutletOwned, IConcurrencyVersioned
{
    public int BillId { get; set; }
    public int OutletId { get; set; }
    public int OrderId { get; set; }
    public int ShiftId { get; set; }
    public int? CustomerId { get; set; }
    public int? DiscountId { get; set; }
    public int CashierUserId { get; set; }
    public string InvoiceNo { get; set; } = "";
    public string FiscalYear { get; set; } = "";
    public DateTime BillDate { get; set; }
    public decimal SubTotal { get; set; }
    /// <summary>Item discounts plus the bill-level discount (gap I5).</summary>
    public decimal DiscountAmount { get; set; }
    /// <summary>Bill-level part of the discount (percentage or flat), before pro-rata spreading.</summary>
    public decimal BillDiscountAmount { get; set; }
    public decimal ServiceCharge { get; set; }
    /// <summary>VAT base: VAT-able lines after discount plus service charge.</summary>
    public decimal TaxableAmount { get; set; }
    /// <summary>VAT-exempt lines after discount (items with no TaxId).</summary>
    public decimal ExemptAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    public decimal PaidAmount { get; set; }
    public string? BuyerName { get; set; }
    public string? BuyerPan { get; set; }
    /// <summary>Points turned into money off at the outlet's point value.</summary>
    public int LoyaltyPointsRedeemed { get; set; }
    /// <summary>Points the bill's member offer (<see cref="Discount.PointsCost"/>) costs; deducted with the redeemed points on payment.</summary>
    public int OfferPointsRedeemed { get; set; }
    public BillStatus Status { get; set; } = BillStatus.Unpaid;
    public int PrintCount { get; set; }
    public string? VoidReason { get; set; }
    public int? VoidedByUserId { get; set; }
    public DateTime? VoidedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public Order? Order { get; set; }
    public Customer? Customer { get; set; }
    public Discount? Discount { get; set; }
    public User? Cashier { get; set; }
    public List<BillItem> Items { get; set; } = [];
    public List<BillTax> Taxes { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];
    public List<CreditNote> CreditNotes { get; set; } = [];

    public decimal Balance => GrandTotal - PaidAmount;
}

public class BillItem
{
    public int BillItemId { get; set; }
    public int BillId { get; set; }
    public int OrderItemId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Item-level discount (gap I5).</summary>
    public int? DiscountId { get; set; }
    public decimal DiscountAmount { get; set; }
    /// <summary>Snapshots so totals can be recalculated without reading the live menu.</summary>
    public bool IsServiceChargeable { get; set; }
    public int? TaxId { get; set; }
    public Bill? Bill { get; set; }
    public OrderItem? OrderItem { get; set; }
}

public class BillTax
{
    public int BillId { get; set; }
    public int TaxId { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public Tax? Tax { get; set; }
}

/// <summary>
/// Money movements. Bill payments (split tender), refunds (negative), reservation deposits (gap I7)
/// and customer credit settlements share this table.
/// </summary>
public class Payment : AuditableEntity
{
    public int PaymentId { get; set; }
    public int OutletId { get; set; }
    public int? BillId { get; set; }
    public int? ShiftId { get; set; }
    public int? ReservationId { get; set; }
    public int? CustomerId { get; set; }
    public int? CreditNoteId { get; set; }
    public PaymentKind Kind { get; set; } = PaymentKind.BillPayment;
    public PaymentMethod Method { get; set; }
    /// <summary>Negative for refunds.</summary>
    public decimal Amount { get; set; }
    public decimal? TenderedAmount { get; set; }
    public decimal? ChangeAmount { get; set; }
    public string? ReferenceNo { get; set; }
    public DateTime PaidAt { get; set; }
    public int ReceivedByUserId { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Success;
    /// <summary>Client key that makes payment retries safe (gap C3). Unique.</summary>
    public string? IdempotencyKey { get; set; }
    public Bill? Bill { get; set; }
}

/// <summary>Credit note that reduces a sale and its VAT after a refund (gap C4).</summary>
public class CreditNote : AuditableEntity, IOutletOwned
{
    public int CreditNoteId { get; set; }
    public int OutletId { get; set; }
    public int BillId { get; set; }
    public string CreditNoteNo { get; set; } = "";
    public string FiscalYear { get; set; } = "";
    public DateTime CreditDate { get; set; }
    public string Reason { get; set; } = "";
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public int IssuedByUserId { get; set; }
    public Bill? Bill { get; set; }
    public List<CreditNoteItem> Items { get; set; } = [];
}

public class CreditNoteItem
{
    public int CreditNoteItemId { get; set; }
    public int CreditNoteId { get; set; }
    public int BillItemId { get; set; }
    public decimal Amount { get; set; }
    public BillItem? BillItem { get; set; }
}
