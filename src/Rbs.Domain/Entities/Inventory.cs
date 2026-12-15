using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

public class InventoryItem : AuditableEntity, IOutletOwned, IConcurrencyVersioned
{
    public int InventoryItemId { get; set; }
    public int OutletId { get; set; }
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal CurrentStock { get; set; }
    public decimal ReorderLevel { get; set; }
    public decimal AverageCost { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public bool IsLow => CurrentStock <= ReorderLevel;

    /// <summary>Weighted average cost after receiving <paramref name="qty"/> at <paramref name="unitCost"/> (FR-INV-05).</summary>
    public void Receive(decimal qty, decimal unitCost)
    {
        if (qty <= 0) throw new DomainException("Received quantity must be positive.");
        var existing = Math.Max(CurrentStock, 0);
        var newQty = existing + qty;
        AverageCost = Money.Round2((existing * AverageCost + qty * unitCost) / newQty);
        CurrentStock += qty;
    }
}

public class StockTransaction
{
    public long StockTxnId { get; set; }
    public int InventoryItemId { get; set; }
    public StockTxnType TxnType { get; set; }
    /// <summary>+ in, - out.</summary>
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public string? ReferenceType { get; set; }
    public int? ReferenceId { get; set; }
    public string? Reason { get; set; }
    public DateTime TxnDate { get; set; }
    public int UserId { get; set; }
    public InventoryItem? InventoryItem { get; set; }
}

/// <summary>Suppliers; OutletId NULL = shared by every branch (gap I9).</summary>
public class Supplier : AuditableEntity
{
    public int SupplierId { get; set; }
    public int? OutletId { get; set; }
    public string Name { get; set; } = "";
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? PanVatNo { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PurchaseOrder : AuditableEntity, IOutletOwned
{
    public int PurchaseOrderId { get; set; }
    public int OutletId { get; set; }
    public int SupplierId { get; set; }
    public string PoNo { get; set; } = "";
    public DateOnly OrderDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;
    public string? SupplierInvoiceNo { get; set; }
    /// <summary>Date goods were last received; used by the purchase VAT register.</summary>
    public DateOnly? ReceivedDate { get; set; }
    public decimal TotalAmount { get; set; }
    /// <summary>Input VAT.</summary>
    public decimal VatAmount { get; set; }
    public Supplier? Supplier { get; set; }
    public List<PurchaseOrderItem> Items { get; set; } = [];
}

public class PurchaseOrderItem
{
    public int PoItemId { get; set; }
    public int PurchaseOrderId { get; set; }
    public int InventoryItemId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal LineTotal { get; set; }
    public InventoryItem? InventoryItem { get; set; }
}
