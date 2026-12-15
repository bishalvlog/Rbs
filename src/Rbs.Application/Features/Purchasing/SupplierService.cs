using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Common.Crud;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Purchasing;

/// <summary>Suppliers of the current outlet plus shared ones (OutletId NULL = all outlets).</summary>
public sealed class SupplierService(IRbsDbContext db, ICurrentUser current) : CrudService<Supplier, SupplierDto, SaveSupplierRequest>(db, current)
{
    protected override Expression<Func<Supplier, int>> Key => s => s.SupplierId;

    protected override Expression<Func<Supplier, SupplierDto>> Projection => s =>
        new SupplierDto(s.SupplierId, s.Name, s.ContactPerson, s.Phone, s.Email, s.PanVatNo, s.Address, s.IsActive, s.OutletId == null);

    // shared suppliers have no outlet, so the default IOutletOwned scope does not apply
    protected override IQueryable<Supplier> Scope(IQueryable<Supplier> query) =>
        query.Where(s => s.OutletId == null || s.OutletId == Current.OutletId);

    protected override IQueryable<Supplier> Sort(IQueryable<Supplier> query) => query.OrderBy(s => s.Name);

    protected override IQueryable<Supplier> Search(IQueryable<Supplier> query, string search) =>
        query.Where(s => s.Name.Contains(search) || (s.ContactPerson != null && s.ContactPerson.Contains(search))
                         || (s.Phone != null && s.Phone.Contains(search)) || (s.PanVatNo != null && s.PanVatNo.Contains(search)));

    protected override Task ApplyAsync(Supplier s, SaveSupplierRequest r, bool isNew, CancellationToken ct)
    {
        s.OutletId = r.AllOutlets ? null : Current.OutletId;
        s.Name = r.Name.Trim();
        s.ContactPerson = r.ContactPerson;
        s.Phone = r.Phone;
        s.Email = r.Email;
        s.PanVatNo = r.PanVatNo;
        s.Address = r.Address;
        s.IsActive = r.IsActive;
        return Task.CompletedTask;
    }

    protected override async Task BeforeDeleteAsync(Supplier s, CancellationToken ct)
    {
        var orders = await Db.PurchaseOrders.CountAsync(p => p.SupplierId == s.SupplierId, ct);
        if (orders > 0) throw new ConflictException($"{s.Name} has {orders} purchase order(s). Deactivate the supplier instead.");
    }
}
