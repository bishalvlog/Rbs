using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Infrastructure.Security;

namespace Rbs.Api.Hubs;

public static class HubGroups
{
    public static string Outlet(int outletId) => $"outlet:{outletId}";
    public static string Kitchen(int outletId) => $"outlet:{outletId}:kitchen";
    public static string Station(int outletId, string station) => $"outlet:{outletId}:station:{station}";

    /// <summary>Outlet of the connection: the token's outlet, or ?outletId= for users with outlet.switch.</summary>
    public static async Task<int> ResolveOutletAsync(HubCallerContext ctx)
    {
        var claimOutlet = int.Parse(ctx.User!.FindFirst(RbsClaims.Outlet)!.Value);
        var http = ctx.GetHttpContext();
        if (http is null || !int.TryParse(http.Request.Query["outletId"], out var requested) || requested == claimOutlet) return claimOutlet;
        var perms = http.RequestServices.GetRequiredService<PermissionService>();
        return await perms.HasAsync(Perm.OutletSwitch) ? requested : claimOutlet;
    }
}

/// <summary>/hubs/kitchen: KotCreated, KotStatusChanged, KotCancelled for one station (?station=code) or all stations.</summary>
[Authorize]
public sealed class KitchenHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var outletId = await HubGroups.ResolveOutletAsync(Context);
        var station = Context.GetHttpContext()?.Request.Query["station"].ToString();
        await Groups.AddToGroupAsync(Context.ConnectionId,
            string.IsNullOrWhiteSpace(station) ? HubGroups.Kitchen(outletId) : HubGroups.Station(outletId, station));
        await base.OnConnectedAsync();
    }
}

/// <summary>/hubs/tables: TableStatusChanged, MenuItemAvailabilityChanged, KotStatusChanged (Ready toasts) and LowStock for an outlet.</summary>
[Authorize]
public sealed class TablesHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Outlet(await HubGroups.ResolveOutletAsync(Context)));
        await base.OnConnectedAsync();
    }
}

public sealed class SignalRNotifier(IHubContext<KitchenHub> kitchen, IHubContext<TablesHub> tables) : IRealtimeNotifier
{
    private Task Kitchen(int outletId, string station, string evt, object payload) =>
        kitchen.Clients.Groups(HubGroups.Station(outletId, station), HubGroups.Kitchen(outletId)).SendAsync(evt, payload);

    public Task KotCreated(int outletId, string stationCode, object kot) => Kitchen(outletId, stationCode, "KotCreated", kot);

    public async Task KotStatusChanged(int outletId, string stationCode, object kot)
    {
        await Kitchen(outletId, stationCode, "KotStatusChanged", kot);
        await tables.Clients.Group(HubGroups.Outlet(outletId)).SendAsync("KotStatusChanged", kot);
    }

    public async Task KotCancelled(int outletId, string stationCode, object kot)
    {
        await Kitchen(outletId, stationCode, "KotCancelled", kot);
        await tables.Clients.Group(HubGroups.Outlet(outletId)).SendAsync("KotCancelled", kot);
    }

    public Task TableStatusChanged(int outletId, object table) => tables.Clients.Group(HubGroups.Outlet(outletId)).SendAsync("TableStatusChanged", table);

    public Task MenuItemAvailabilityChanged(int outletId, object payload) =>
        tables.Clients.Group(HubGroups.Outlet(outletId)).SendAsync("MenuItemAvailabilityChanged", payload);

    public Task LowStock(int outletId, object payload) => tables.Clients.Group(HubGroups.Outlet(outletId)).SendAsync("LowStock", payload);
}
