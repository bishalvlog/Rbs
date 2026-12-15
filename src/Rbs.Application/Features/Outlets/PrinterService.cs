using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common.Crud;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Outlets;

/// <summary>Network printers of the current outlet: a kitchen station's KOT printer, or the bill printer when no station.</summary>
public sealed class PrinterService(IRbsDbContext db, ICurrentUser current) : CrudService<Printer, PrinterDto, SavePrinterRequest>(db, current)
{
    protected override Expression<Func<Printer, int>> Key => p => p.PrinterId;

    protected override Expression<Func<Printer, PrinterDto>> Projection => p =>
        new PrinterDto(p.PrinterId, p.Name, p.Address, p.KitchenStationId, p.KitchenStation != null ? p.KitchenStation.Name : null, p.PaperWidthMm, p.IsActive);

    protected override IQueryable<Printer> Sort(IQueryable<Printer> query) => query.OrderBy(p => p.Name);

    protected override IQueryable<Printer> Search(IQueryable<Printer> query, string search) =>
        query.Where(p => p.Name.Contains(search) || (p.Address != null && p.Address.Contains(search)));

    protected override async Task ApplyAsync(Printer p, SavePrinterRequest r, bool isNew, CancellationToken ct)
    {
        if (r.KitchenStationId.HasValue
            && !await Db.KitchenStations.AnyAsync(s => s.KitchenStationId == r.KitchenStationId && s.OutletId == Current.OutletId, ct))
            throw new DomainException("Kitchen station not found.");
        p.Name = r.Name.Trim();
        p.Address = r.Address;
        p.KitchenStationId = r.KitchenStationId;
        p.PaperWidthMm = r.PaperWidthMm;
        p.IsActive = r.IsActive;
    }
}
