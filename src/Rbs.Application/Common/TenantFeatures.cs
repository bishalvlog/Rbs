namespace Rbs.Application.Common;

/// <summary>
/// Optional modules that can be switched on per client in the tenant catalog ("*" switches on all of them).
/// Client-specific behaviour goes behind one of these flags instead of into a separate code branch.
/// </summary>
public static class TenantFeatures
{
    public const string All = "*";
    public const string Inventory = "inventory";
    public const string Purchasing = "purchasing";
    public const string Reservations = "reservations";
    public const string KotPrinting = "kot-printing";

    public static readonly IReadOnlyList<string> Known = [Inventory, Purchasing, Reservations, KotPrinting];
}
