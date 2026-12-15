namespace Rbs.Application.Common;

public enum SettingType { Bool, Int }

/// <param name="OutletOverride">Whether an outlet may set its own value instead of the global one.</param>
public sealed record SettingDefinition(string Key, SettingType Type, string Default, string Description, bool OutletOverride,
    int? Min = null, int? Max = null);

/// <summary>
/// The system settings an admin can change at runtime. Only settings listed here can be stored, and each one is read by
/// the code that it controls, so the settings screen never shows a switch that does nothing.
/// </summary>
public static class SystemSettingKeys
{
    public const string AllowNegativeStock = "inventory.allowNegativeStock";
    public const string MaxFailedLogins = "security.maxFailedLogins";
    public const string LockoutMinutes = "security.lockoutMinutes";
    public const string ApprovalSeconds = "security.managerApprovalSeconds";

    public static readonly IReadOnlyDictionary<string, SettingDefinition> All = new SettingDefinition[]
    {
        new(AllowNegativeStock, SettingType.Bool, "false", "Allow stock adjustments that take an item below zero", OutletOverride: true),
        new(MaxFailedLogins, SettingType.Int, "5", "Wrong passwords or PINs in a row before the account locks", OutletOverride: false, Min: 3, Max: 20),
        new(LockoutMinutes, SettingType.Int, "15", "Minutes an account stays locked after too many wrong tries", OutletOverride: false, Min: 1, Max: 1440),
        new(ApprovalSeconds, SettingType.Int, "60", "Seconds a manager's PIN approval stays valid", OutletOverride: false, Min: 15, Max: 600),
    }.ToDictionary(d => d.Key);
}
