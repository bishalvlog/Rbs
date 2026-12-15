using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Common.Crud;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Outlets;

/// <summary>Kitchen stations of the current outlet (KOTs are split per station, FR-ORD-03).</summary>
public sealed class KitchenStationService(IRbsDbContext db, ICurrentUser current)
    : CrudService<KitchenStation, KitchenStationDto, SaveKitchenStationRequest>(db, current)
{
    protected override string EntityName => "Kitchen station";

    protected override Expression<Func<KitchenStation, int>> Key => s => s.KitchenStationId;

    protected override Expression<Func<KitchenStation, KitchenStationDto>> Projection => s =>
        new KitchenStationDto(s.KitchenStationId, s.Code, s.Name, s.IsActive);

    protected override IQueryable<KitchenStation> Sort(IQueryable<KitchenStation> query) => query.OrderBy(s => s.Name);

    protected override IQueryable<KitchenStation> Search(IQueryable<KitchenStation> query, string search) =>
        query.Where(s => s.Code.Contains(search) || s.Name.Contains(search));

    protected override async Task ApplyAsync(KitchenStation s, SaveKitchenStationRequest r, bool isNew, CancellationToken ct)
    {
        var code = r.Code.Trim();
        if (await Db.KitchenStations.AnyAsync(x => x.OutletId == Current.OutletId && x.Code == code && x.KitchenStationId != s.KitchenStationId, ct))
            throw new ConflictException($"Station code '{code}' already exists.");
        s.Code = code;
        s.Name = r.Name.Trim();
        s.IsActive = r.IsActive;
    }

    protected override async Task BeforeDeleteAsync(KitchenStation s, CancellationToken ct)
    {
        var items = await Db.MenuItems.CountAsync(i => i.KitchenStationId == s.KitchenStationId, ct);
        var printers = await Db.Printers.CountAsync(p => p.KitchenStationId == s.KitchenStationId, ct);
        if (items + printers > 0)
            throw new ConflictException($"{items} menu item(s) and {printers} printer(s) still use station '{s.Code}'. Move them first, or deactivate the station.");
    }
}
