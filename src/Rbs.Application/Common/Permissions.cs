namespace Rbs.Application.Common;

/// <summary>
/// Permission codes. The backend document's codes plus the ones the frontend proposed (gap I14)
/// and a few the requirements need (staff, reprint, outlet switching, customer credit).
/// </summary>
public static class Perm
{
    public const string TableView = "table.view";
    public const string ReservationManage = "reservation.manage";
    public const string MenuView = "menu.view";
    public const string MenuManage = "menu.manage";
    public const string OrderCreate = "order.create";
    public const string OrderVoid = "order.void";
    public const string KotUpdate = "kot.update";
    public const string BillCreate = "bill.create";
    public const string BillVoid = "bill.void";
    public const string BillRefund = "bill.refund";
    public const string BillPrint = "bill.print";
    public const string BillReprint = "bill.reprint";
    public const string DiscountApply = "discount.apply";
    public const string DiscountApprove = "discount.approve";
    public const string PaymentCreate = "payment.create";
    public const string ShiftManage = "shift.manage";
    public const string StaffManage = "staff.manage";
    public const string CustomerView = "customer.view";
    public const string LoyaltyAdjust = "loyalty.adjust";
    public const string StockView = "stock.view";
    public const string StockAdjust = "stock.adjust";
    public const string PurchaseManage = "purchase.manage";
    public const string ReportView = "report.view";
    public const string SettingsManage = "settings.manage";
    public const string UserManage = "user.manage";
    public const string RoleManage = "role.manage";
    public const string AuditView = "audit.view";
    public const string ErrorView = "error.view";
    public const string ErrorManage = "error.manage";
    public const string OutletSwitch = "outlet.switch";

    /// <summary>Actions a manager can authorise for someone else with a PIN (FR-AUTH-05).</summary>
    public static readonly IReadOnlySet<string> Overridable = new HashSet<string>
    {
        OrderVoid, BillVoid, BillRefund, BillReprint, DiscountApprove,
    };

    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        [TableView] = "View the floor plan",
        [ReservationManage] = "Create, edit and cancel reservations",
        [MenuView] = "View the menu",
        [MenuManage] = "Manage categories, items and recipes",
        [OrderCreate] = "Open orders, add items, send KOT",
        [OrderVoid] = "Void items already sent to the kitchen",
        [KotUpdate] = "Update KOT status on the kitchen display",
        [BillCreate] = "Generate and split bills",
        [BillVoid] = "Void a bill (same day)",
        [BillRefund] = "Refund a bill (credit note)",
        [BillPrint] = "Print bills and view bill history",
        [BillReprint] = "Reprint a bill (marked COPY)",
        [DiscountApply] = "Apply discounts within the limit",
        [DiscountApprove] = "Approve discounts above the limit",
        [PaymentCreate] = "Record payments",
        [ShiftManage] = "Open and close cashier shifts",
        [StaffManage] = "Maintain staff records",
        [CustomerView] = "Search and add customers",
        [LoyaltyAdjust] = "Manually adjust members' loyalty points",
        [StockView] = "View stock",
        [StockAdjust] = "Record wastage and adjustments",
        [PurchaseManage] = "Suppliers, purchase orders and receiving",
        [ReportView] = "View dashboard and reports",
        [SettingsManage] = "Outlet settings, taxes, discounts, tables, printers",
        [UserManage] = "Create and edit user logins",
        [RoleManage] = "Create, edit and delete roles and their permissions",
        [AuditView] = "View the audit log",
        [ErrorView] = "View the error log",
        [ErrorManage] = "Change the status of logged errors and open the background jobs dashboard",
        [OutletSwitch] = "Work on any outlet",
    };

    public static IEnumerable<string> All => Descriptions.Keys;
}

public static class SequenceKeys
{
    public const string Invoice = "INV";
    public const string CreditNote = "CN";
    public const string PurchaseOrder = "PO";
    public const string Order = "ORD";
    public const string Kot = "KOT";
}
