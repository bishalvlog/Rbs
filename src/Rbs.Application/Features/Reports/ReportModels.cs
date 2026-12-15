namespace Rbs.Application.Features.Reports;

public sealed record ReportColumn(string Key, string Label, string Type = "text");

/// <summary>A tabular report: the same shape feeds the screen, the PDF export and the Excel export (FR-RPT-05).</summary>
public sealed record ReportResult(string Key, string Title, string OutletName, string PeriodLabel, IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows, Dictionary<string, object?>? Totals, string? ChartLabelKey, string? ChartValueKey);

public sealed record ReportQuery(DateOnly? From, DateOnly? To, string? Month);

public sealed record DashboardSummaryDto(DateOnly Date, decimal TodaySales, int BillCount, decimal AverageBill, int OpenTables, int TotalTables,
    int OpenOrders, IReadOnlyList<TopItemDto> TopItems, IReadOnlyList<HourlySalesDto> Hourly, IReadOnlyList<MethodAmountDto> PaymentSplit,
    IReadOnlyList<LowStockDto> LowStock, decimal YesterdaySales);
public sealed record TopItemDto(string Name, decimal Quantity, decimal Amount);
public sealed record HourlySalesDto(int Hour, decimal Amount);
public sealed record MethodAmountDto(string Method, decimal Amount);
public sealed record LowStockDto(int InventoryItemId, string Name, decimal CurrentStock, decimal ReorderLevel, string Unit);

public static class ReportKeys
{
    public const string DailySales = "daily-sales";
    public const string ItemSales = "item-sales";
    public const string CategorySales = "category-sales";
    public const string PaymentMethods = "payment-methods";
    public const string DiscountsVoids = "discounts-voids";
    public const string WaiterPerformance = "waiter-performance";
    public const string SalesVatRegister = "sales-vat-register";
    public const string PurchaseVatRegister = "purchase-vat-register";
    public const string StockCurrent = "stock-current";
    public const string StockMovement = "stock-movement";
    public const string Wastage = "wastage";
    public const string ConsumptionVsSales = "consumption-vs-sales";

    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [DailySales] = "Daily sales",
        [ItemSales] = "Item-wise sales",
        [CategorySales] = "Category-wise sales",
        [PaymentMethods] = "Payment-method summary",
        [DiscountsVoids] = "Discounts and voids",
        [WaiterPerformance] = "Waiter performance",
        [SalesVatRegister] = "Sales VAT register (sales book)",
        [PurchaseVatRegister] = "Purchase VAT register (purchase book)",
        [StockCurrent] = "Current stock",
        [StockMovement] = "Stock movement",
        [Wastage] = "Wastage",
        [ConsumptionVsSales] = "Consumption vs sales",
    };
}
