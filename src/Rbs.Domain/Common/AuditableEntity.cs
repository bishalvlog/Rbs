namespace Rbs.Domain.Common;

/// <summary>
/// Base for every business table: audit columns and soft delete (set by the SaveChanges interceptor).
/// </summary>
public abstract class AuditableEntity
{
    public DateTime CreatedAt { get; set; }
    public int? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
}

/// <summary>Marks entities that carry an OutletId (multi-branch support).</summary>
public interface IOutletOwned
{
    int OutletId { get; }
}

/// <summary>Entities with a SQL Server rowversion used for optimistic concurrency.</summary>
public interface IConcurrencyVersioned
{
    byte[] RowVersion { get; set; }
}
