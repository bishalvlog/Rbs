using Rbs.Domain.Common;

namespace Rbs.Domain.Entities;

/// <summary>
/// A screen in the app's navigation menu (a tree). Each action is granted by holding ALL the permission codes mapped to it,
/// so the sidebar the frontend draws and the checks the API makes come from the same role permissions and cannot drift.
/// An action with no codes does not apply to the screen (e.g. Dashboard has only View). A parent with no View codes is shown
/// when any child is.
/// </summary>
public class NavMenu : AuditableEntity
{
    public int NavMenuId { get; set; }
    public int? ParentId { get; set; }
    /// <summary>Stable id the frontend keys on, e.g. "inventory".</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Route { get; set; }
    public string? Icon { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public List<string> ViewPermissions { get; set; } = [];
    public List<string> AddPermissions { get; set; } = [];
    public List<string> EditPermissions { get; set; } = [];
    public List<string> DeletePermissions { get; set; } = [];
    public NavMenu? Parent { get; set; }
}

/// <summary>
/// A value for one of the known system settings (SystemSettingKeys): OutletId NULL is the global value, otherwise an
/// override for that outlet. Settings without a row use their built-in default.
/// </summary>
public class SystemSetting : AuditableEntity
{
    public int SystemSettingId { get; set; }
    public string Key { get; set; } = "";
    public int? OutletId { get; set; }
    public string Value { get; set; } = "";
}
