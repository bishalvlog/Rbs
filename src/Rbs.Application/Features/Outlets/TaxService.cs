using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Common.Crud;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Outlets;

/// <summary>Tax rates, shared across outlets (gap I9).</summary>
public sealed class TaxService(IRbsDbContext db, ICurrentUser current) : CrudService<Tax, TaxDto, SaveTaxRequest>(db, current)
{
    protected override Expression<Func<Tax, int>> Key => t => t.TaxId;

    protected override Expression<Func<Tax, TaxDto>> Projection => t =>
        new TaxDto(t.TaxId, t.Name, t.Rate, t.IsInclusive, t.EffectiveFrom, t.EffectiveTo, t.IsActive);

    protected override IQueryable<Tax> Sort(IQueryable<Tax> query) => query.OrderBy(t => t.Name);

    protected override IQueryable<Tax> Search(IQueryable<Tax> query, string search) => query.Where(t => t.Name.Contains(search));

    protected override Task ApplyAsync(Tax t, SaveTaxRequest r, bool isNew, CancellationToken ct)
    {
        t.Name = r.Name.Trim();
        t.Rate = r.Rate;
        t.IsInclusive = r.IsInclusive;
        t.EffectiveFrom = r.EffectiveFrom;
        t.EffectiveTo = r.EffectiveTo;
        t.IsActive = r.IsActive;
        return Task.CompletedTask;
    }

    /// <summary>A tax printed on an invoice is part of the VAT record: it can end (EffectiveTo) or be deactivated, not deleted.</summary>
    protected override async Task BeforeDeleteAsync(Tax t, CancellationToken ct)
    {
        var bills = await Db.BillTaxes.CountAsync(b => b.TaxId == t.TaxId, ct);
        if (bills > 0) throw new ConflictException($"'{t.Name}' is on {bills} bill(s). Set an end date or deactivate it instead.");
    }
}
