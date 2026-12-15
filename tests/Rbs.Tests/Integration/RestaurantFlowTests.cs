using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Rbs.Tests.Integration;

[Collection(ApiCollection.Name)]
public class RestaurantFlowTests(ApiFactory api)
{
    private static readonly SemaphoreSlim ShiftGate = new(1, 1);

    private static Dictionary<string, string> Key() => new() { ["Idempotency-Key"] = Guid.NewGuid().ToString() };

    private async Task<HttpClient> WithShiftAsync(string username)
    {
        var client = await api.SignInAsync(username);
        await ShiftGate.WaitAsync();
        try
        {
            var current = await client.GetAsync("/api/v1/shifts/current");
            if (current.StatusCode == HttpStatusCode.NoContent) await client.PostJsonAsync("shifts/open", new { openingCash = 5000 });
        }
        finally { ShiftGate.Release(); }
        return client;
    }

    private static async Task<int> MenuItemIdAsync(HttpClient c, string name)
    {
        var cats = await c.GetJsonAsync("menu/categories");
        return cats.EnumerateArray().SelectMany(x => x.GetProperty("items").EnumerateArray()).First(i => i.Str("name") == name).Int("menuItemId");
    }

    private static async Task<int> TableIdAsync(HttpClient c, string tableNo) =>
        (await c.GetJsonAsync("tables")).EnumerateArray().First(t => t.Str("tableNo") == tableNo).Int("tableId");

    /// <summary>A waiter seats a table, orders and sends the KOT; the cashier generates one bill.</summary>
    private async Task<(HttpClient Cashier, JsonElement Bill)> BilledOrderAsync(string tableNo, params (string Item, decimal Qty)[] lines)
    {
        var cashier = await WithShiftAsync("hari.cashier");
        var waiter = await api.SignInAsync("ram.waiter");
        var order = await waiter.PostJsonAsync("orders", new { orderType = "DineIn", tableId = await TableIdAsync(waiter, tableNo), guestCount = 2 });
        var items = new List<object>();
        foreach (var (item, qty) in lines) items.Add(new { menuItemId = await MenuItemIdAsync(waiter, item), quantity = qty });
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/items", new { items, rowVersion = order.Str("rowVersion") });
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/kot");
        var bills = await cashier.PostJsonAsync($"orders/{order.Int("orderId")}/bills", new { mode = "Single", rowVersion = order.Str("rowVersion") });
        return (cashier, bills[0]);
    }

    [Fact]
    public async Task Order_to_payment_deducts_stock_and_frees_the_table()
    {
        var store = await api.SignInAsync("store");
        static decimal CokeStock(JsonElement items) => items.EnumerateArray().First(i => i.Str("name") == "Coke 250ml").Dec("currentStock");
        var before = CokeStock(await store.GetJsonAsync("inventory/items"));

        var (cashier, bill) = await BilledOrderAsync("T2", ("Chicken Momo", 2), ("Coke", 2));

        // Coke is not service-chargeable: SC is 10% of the momo only.
        bill.Dec("serviceCharge").Should().Be(56);
        (bill.Dec("subTotal") + bill.Dec("serviceCharge") + bill.Dec("vatAmount") + bill.Dec("roundOff")).Should().Be(bill.Dec("grandTotal"));

        var paid = await cashier.PostJsonAsync($"bills/{bill.Int("billId")}/payments",
            new { method = "Cash", amount = bill.Dec("grandTotal"), tenderedAmount = 2000 }, Key());

        paid.Str("status").Should().Be("Paid");
        paid.GetProperty("payments")[0].Dec("changeAmount").Should().Be(2000 - bill.Dec("grandTotal"));
        CokeStock(await store.GetJsonAsync("inventory/items")).Should().Be(before - 2);
        (await cashier.GetJsonAsync("tables")).EnumerateArray().First(t => t.Str("tableNo") == "T2").Str("status").Should().Be("Cleaning");
    }

    [Fact]
    public async Task Retried_payment_with_the_same_idempotency_key_is_recorded_once()
    {
        var (cashier, bill) = await BilledOrderAsync("T3", ("Veg Momo", 1));
        var headers = Key();
        var body = new { method = "Card", amount = 100m, referenceNo = "APPR-1" };

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => cashier.PostRawAsync($"bills/{bill.Int("billId")}/payments", body, headers)));
        results.Should().OnlyContain(r => r.IsSuccessStatusCode);

        var after = await cashier.GetJsonAsync($"bills/{bill.Int("billId")}");
        after.GetProperty("payments").GetArrayLength().Should().Be(1);
        after.Dec("paidAmount").Should().Be(100);
        after.Str("status").Should().Be("PartiallyPaid");
    }

    [Fact]
    public async Task Payment_without_idempotency_key_is_rejected()
    {
        var (cashier, bill) = await BilledOrderAsync("T4", ("Masala Tea", 1));
        var res = await cashier.PostRawAsync($"bills/{bill.Int("billId")}/payments", new { method = "Cash", amount = 10m, tenderedAmount = 10m });
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Invoice_numbers_stay_unique_and_gapless_under_concurrency()
    {
        var cashier = await WithShiftAsync("hari.cashier");
        var waiter = await api.SignInAsync("gita.waiter");
        var tea = await MenuItemIdAsync(waiter, "Masala Tea");
        var orders = new List<JsonElement>();
        foreach (var table in new[] { "R1", "R2", "R3", "R4", "R5" })
        {
            var o = await waiter.PostJsonAsync("orders", new { orderType = "DineIn", tableId = await TableIdAsync(waiter, table), guestCount = 1 });
            o = await waiter.PostJsonAsync($"orders/{o.Int("orderId")}/items", new { items = new[] { new { menuItemId = tea, quantity = 1 } }, rowVersion = o.Str("rowVersion") });
            orders.Add(await waiter.PostJsonAsync($"orders/{o.Int("orderId")}/kot"));
        }

        var bills = await Task.WhenAll(orders.Select(o => cashier.PostJsonAsync($"orders/{o.Int("orderId")}/bills", new { mode = "Single", rowVersion = o.Str("rowVersion") })));

        var numbers = bills.Select(b => int.Parse(b[0].Str("invoiceNo"))).Order().ToList();
        numbers.Should().OnlyHaveUniqueItems();
        (numbers[^1] - numbers[0]).Should().Be(numbers.Count - 1);
    }

    [Fact]
    public async Task Voiding_a_bill_needs_a_manager_pin_and_is_audited()
    {
        var (cashier, bill) = await BilledOrderAsync("T5", ("Chicken Momo", 1));
        var id = bill.Int("billId");

        var denied = await cashier.PostRawAsync($"bills/{id}/void", new { reason = "Wrong table" });
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await denied.Content.ReadFromJsonAsync<JsonElement>();
        problem.Str("permission").Should().Be("bill.void");
        problem.GetProperty("overridable").GetBoolean().Should().BeTrue();

        var approvers = await cashier.GetJsonAsync("auth/approvers?permission=bill.void");
        var manager = approvers.EnumerateArray().First(a => a.Str("role") == "Manager").Int("userId");
        var wrong = await cashier.PostRawAsync("auth/verify-pin", new { approverUserId = manager, pin = "0000", permission = "bill.void" });
        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var token = (await cashier.PostJsonAsync("auth/verify-pin", new { approverUserId = manager, pin = "4821", permission = "bill.void" })).Str("token");
        var pinHeader = new Dictionary<string, string> { ["X-Override-Token"] = token };
        var voided = await cashier.PostJsonAsync($"bills/{id}/void", new { reason = "Wrong table" }, pinHeader);
        voided.Str("status").Should().Be("Void");

        // An override token is good for one action only.
        (await cashier.PostRawAsync($"bills/{id}/void", new { reason = "again" }, pinHeader)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var admin = await api.SignInAsync("admin", "Admin123!");
        var logs = await admin.GetJsonAsync("audit-logs?action=Void&entity=Bill&pageSize=100");
        logs.GetProperty("items").EnumerateArray().Should()
            .Contain(l => l.Str("entityId") == id.ToString() && l.GetProperty("approvedByName").GetString() == "Sita Shrestha");
    }

    [Fact]
    public async Task Partial_refund_issues_a_credit_note()
    {
        var (cashier, bill) = await BilledOrderAsync("T6", ("Paneer Tikka", 1));
        var id = bill.Int("billId");
        await cashier.PostJsonAsync($"bills/{id}/payments", new { method = "Cash", amount = bill.Dec("grandTotal"), tenderedAmount = bill.Dec("grandTotal") }, Key());

        var manager = await WithShiftAsync("sita.manager");
        var refunded = await manager.PostJsonAsync($"bills/{id}/refund", new { amount = 100m, reason = "Cold food" }, Key());

        var note = refunded.GetProperty("creditNotes").EnumerateArray().Single();
        note.Dec("totalAmount").Should().Be(100);
        note.Dec("vatAmount").Should().Be(Math.Round(bill.Dec("vatAmount") * 100 / bill.Dec("grandTotal"), 2, MidpointRounding.AwayFromZero));
        note.Str("creditNoteNo").Should().StartWith("CN-");
        refunded.Dec("refundableAmount").Should().Be(bill.Dec("grandTotal") - 100);

        // Refunding the rest reverses exactly the bill's VAT across both notes and marks the bill refunded.
        var full = await manager.PostJsonAsync($"bills/{id}/refund", new { amount = refunded.Dec("refundableAmount"), reason = "Cold food" }, Key());
        full.Str("status").Should().Be("Refunded");
        full.GetProperty("creditNotes").EnumerateArray().Sum(n => n.Dec("vatAmount")).Should().Be(bill.Dec("vatAmount"));
    }

    [Fact]
    public async Task Login_locks_after_five_wrong_passwords()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        var roles = await admin.GetJsonAsync("roles");
        var waiterRole = roles.EnumerateArray().First(r => r.Str("name") == "Waiter").Int("roleId");
        await admin.PostJsonAsync("users", new { username = "lock.test", roleId = waiterRole, password = "Password1" });

        var client = api.CreateClient();
        for (var i = 0; i < 4; i++)
            (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "lock.test", password = "wrong-password" }))
                .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // The fifth failure locks the account and says so.
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "lock.test", password = "wrong-password" }))
            .StatusCode.Should().Be((HttpStatusCode)423);

        var locked = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "lock.test", password = "Password1" });
        locked.StatusCode.Should().Be((HttpStatusCode)423);
    }

    [Fact]
    public async Task Audit_log_rows_cannot_be_changed()
    {
        await using var conn = new NpgsqlConnection(api.ConnectionString);
        await conn.OpenAsync();
        var update = new NpgsqlCommand("UPDATE \"AuditLogs\" SET \"Action\" = 'Tampered'", conn);
        await FluentActions.Awaiting(() => update.ExecuteNonQueryAsync()).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
    }

    [Fact]
    public async Task Validation_errors_come_back_as_problem_details()
    {
        var waiter = await api.SignInAsync("ram.waiter");
        var res = await waiter.PostRawAsync("orders", new { orderType = "DineIn", guestCount = 2 });
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errors").TryGetProperty("tableId", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Kitchen_staff_cannot_list_bills()
    {
        var kitchen = await api.SignInAsync("kitchen");
        (await kitchen.GetAsync("/api/v1/bills")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
