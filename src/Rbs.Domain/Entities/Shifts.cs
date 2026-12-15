using Rbs.Domain.Common;
using Rbs.Domain.Enums;

namespace Rbs.Domain.Entities;

public class Shift : AuditableEntity, IOutletOwned
{
    public int ShiftId { get; set; }
    public int OutletId { get; set; }
    public int UserId { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public decimal OpeningCash { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal? ClosingCash { get; set; }
    public decimal? CashDifference { get; set; }
    public ShiftStatus Status { get; set; } = ShiftStatus.Open;
    public int? ClosedByUserId { get; set; }
    /// <summary>Frozen Z-report (JSON) written at close; reprints read this so the report never changes.</summary>
    public string? ZReportSnapshot { get; set; }
    public User? User { get; set; }
    public List<ShiftTotal> Totals { get; set; } = [];
}

/// <summary>Frozen per-method totals written at shift close so a Z-report never changes (gap I10).</summary>
public class ShiftTotal
{
    public int ShiftId { get; set; }
    public PaymentMethod Method { get; set; }
    public decimal Expected { get; set; }
    public decimal Counted { get; set; }
    public decimal Difference { get; set; }
}
