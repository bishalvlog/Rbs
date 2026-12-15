using System.Net;
using System.Text.Json;

namespace Rbs.Tests.Integration;

/// <summary>Order changes after opening, the kitchen display, bill splits, discounts, credit and printing.</summary>
[Collection(ApiCollection.Name)]
public class OrderLifecycleTests(ApiFactory api)
{
    private static readonly SemaphoreSlim ShiftGate = new(1, 1);
    private static IEnumerable<JsonElement> Arr(JsonElement e) => e.EnumerateArray();
    private static Dictionary<string, string> Key() => new() { ["Idempotency-Key"] = Guid.NewGuid().ToString() };

    private async Task<HttpClient> CashierAsync()
    {
        var client = await api.SignInAsync("hari.cashier");
        await ShiftGate.WaitAsync();
        try
        {
            if ((await client.GetAsync("/api/v1/shifts/current")).StatusCode == HttpStatusCode.NoContent)
                await client.PostJsonAsync("shifts/open", new { openingCash = 5000 });
        }
        finally { ShiftGate.Release(); }
        return client;
    }

    private static async Task<int> ItemAsync(HttpClient c, string name) =>
        Arr(await c.GetJsonAsync("menu/categories")).SelectMany(x => Arr(x.GetProperty("items"))).First(i => i.Str("name") == name).Int("menuItemId");

    private static async Task<int> FreeTableAsync(HttpClient c, params string[] except) =>
        Arr(await c.GetJsonAsync("tables")).First(t => t.Str("status") == "Available" && !except.Contains(t.Str("tableNo"))).Int("tableId");

    private static async Task<JsonElement> OpenWithItemsAsync(HttpClient waiter, int tableId, params (string Item, decimal Qty)[] lines)
    {
        var order = await waiter.PostJsonAsync("orders", new { orderType = "DineIn", tableId, guestCount = 2 });
        var items = new List<object>();
        foreach (var (item, qty) in lines) items.Add(new { menuItemId = await ItemAsync(waiter, item), quantity = qty, specialInstructions = "less spicy" });
        return await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/items", new { items, rowVersion = order.Str("rowVersion") });
    }

    [Fact]
    public async Task Orders_can_be_updated_transferred_merged_and_cancelled()
    {
        await CashierAsync();
        var waiter = await api.SignInAsync("gita.waiter");
        var first = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Masala Tea", 2));
        var id = first.Int("orderId");

        var updated = await waiter.PutJsonAsync($"orders/{id}", new { guestCount = 4, notes = "Window seat", rowVersion = first.Str("rowVersion") });
        updated.Int("guestCount").Should().Be(4);
        await waiter.PutRawAsync($"orders/{id}", new { guestCount = 3, rowVersion = first.Str("rowVersion") }).ProblemAsync(HttpStatusCode.Conflict);

        var target = await FreeTableAsync(waiter);
        var moved = await waiter.PostJsonAsync($"orders/{id}/transfer", new { tableId = target });
        moved.Int("tableId").Should().Be(target);

        var second = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Juju Dhau", 1));
        var merged = await waiter.PostJsonAsync($"orders/{id}/merge", new { sourceOrderId = second.Int("orderId") });
        Arr(merged.GetProperty("items")).Select(i => i.Str("name")).Should().Contain(["Masala Tea", "Juju Dhau"]);
        (await waiter.GetJsonAsync($"orders/{second.Int("orderId")}")).Str("status").Should().Be("Cancelled");

        Arr(await waiter.GetJsonAsync("orders?status=Open")).Should().Contain(o => o.Int("orderId") == id);
        (await waiter.PostRawAsync($"orders/{id}/cancel", new { reason = "Guests left" })).IsSuccessStatusCode.Should().BeTrue();
        (await waiter.GetJsonAsync($"orders/{id}")).Str("status").Should().Be("Cancelled");

        var sent = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Veg Momo", 1));
        sent = await waiter.PostJsonAsync($"orders/{sent.Int("orderId")}/kot");
        (await waiter.PostRawAsync($"orders/{sent.Int("orderId")}/cancel", new { reason = "x" })).IsSuccessStatusCode.Should().BeFalse("sent items must be voided first");
    }

    [Fact]
    public async Task The_kitchen_moves_kots_through_their_statuses_and_gets_void_tickets()
    {
        await CashierAsync();
        var waiter = await api.SignInAsync("ram.waiter");
        var order = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Chicken Sekuwa", 1), ("Lemon Soda", 2));
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/kot");
        order.GetProperty("kots").GetArrayLength().Should().Be(2, "one KOT per station (tandoor and bar)");

        var kitchen = await api.SignInAsync("kitchen");
        var kotId = order.GetProperty("kots")[0].Int("kotId");
        (await kitchen.GetJsonAsync($"kots/{kotId}")).Str("status").Should().Be("New");
        Arr(await kitchen.GetJsonAsync("kots?status=New")).Should().Contain(k => k.Int("kotId") == kotId);
        (await kitchen.PatchJsonAsync($"kots/{kotId}/status", new { status = "Preparing" })).Str("status").Should().Be("Preparing");
        (await kitchen.PatchJsonAsync($"kots/{kotId}/status", new { status = "Ready" })).Str("status").Should().Be("Ready");
        (await kitchen.PatchJsonAsync($"kots/{kotId}/status", new { status = "Served" })).Str("status").Should().Be("Served");
        (await kitchen.PostRawAsync($"kots/{kotId}/printed")).IsSuccessStatusCode.Should().BeTrue();
        await FluentActions.Awaiting(() => kitchen.PatchJsonAsync($"kots/{kotId}/status", new { status = "New" }))
            .Should().ThrowAsync<HttpRequestException>("a KOT cannot go backwards");

        var station = order.GetProperty("kots")[1].Str("stationCode");
        Arr(await kitchen.GetJsonAsync($"kots?station={station}")).Should().NotBeEmpty();

        var manager = await api.SignInAsync("sita.manager");
        var soda = Arr(order.GetProperty("items")).First(i => i.Str("name") == "Lemon Soda").Int("orderItemId");
        var afterVoid = await manager.DeleteRawAsync($"orders/{order.Int("orderId")}/items/{soda}", new { reason = "Ordered by mistake" });
        afterVoid.IsSuccessStatusCode.Should().BeTrue(await afterVoid.Content.ReadAsStringAsync());
        Arr(await kitchen.GetJsonAsync("kots")).Should().Contain(k => k.GetProperty("isCancellation").GetBoolean() && k.Int("orderId") == order.Int("orderId"));
    }

    [Fact]
    public async Task Bills_split_equally_or_by_item_take_discounts_and_customers_and_print()
    {
        var cashier = await CashierAsync();
        var waiter = await api.SignInAsync("ram.waiter");
        var order = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Thakali Set", 2), ("Masala Tea", 3));
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/kot");

        var equal = await cashier.PostJsonAsync($"orders/{order.Int("orderId")}/bills", new { mode = "Equal", ways = 3, rowVersion = order.Str("rowVersion") });
        equal.GetArrayLength().Should().Be(3);
        Arr(equal).Sum(b => b.Dec("subTotal")).Should().Be(2 * 650m + 3 * 90m);

        var first = equal[0];
        var withDiscount = await cashier.PostJsonAsync($"bills/{first.Int("billId")}/discount", new { scope = "Bill", discountType = "Percentage", value = 5m, redeemPoints = 0 });
        withDiscount.Dec("discountAmount").Should().BeGreaterThan(0);
        var tooBig = await cashier.PostRawAsync($"bills/{first.Int("billId")}/discount", new { scope = "Bill", discountType = "Percentage", value = 50m, redeemPoints = 0 });
        tooBig.StatusCode.Should().Be(HttpStatusCode.Forbidden, "over the approval limit needs a manager");

        var customer = await cashier.PostJsonAsync("customers", new { fullName = "Pemba Sherpa", phone = "9844444444", panNo = "601111111" });
        var withCustomer = await cashier.PutJsonAsync($"bills/{first.Int("billId")}/customer", new { customerId = customer.Int("customerId") });
        withCustomer.Str("customerName").Should().Be("Pemba Sherpa");
        var buyer = await cashier.PutJsonAsync($"bills/{equal[1].Int("billId")}/customer", new { buyerName = "Everest Treks Pvt Ltd", buyerPan = "302222222" });
        buyer.Str("buyerPan").Should().Be("302222222");

        // Credit sale to the customer, settled later.
        var credit = await cashier.PostJsonAsync($"bills/{first.Int("billId")}/payments", new { method = "Credit", amount = withCustomer.Dec("grandTotal") }, Key());
        credit.Str("status").Should().Be("Paid");
        (await cashier.GetJsonAsync($"customers/{customer.Int("customerId")}")).Dec("creditOutstanding").Should().Be(withCustomer.Dec("grandTotal"));
        var settled = await cashier.PostJsonAsync($"customers/{customer.Int("customerId")}/credit-settlements", new { amount = withCustomer.Dec("grandTotal"), method = "Cash" });
        settled.Dec("creditOutstanding").Should().Be(0);
        var history = await cashier.GetJsonAsync($"customers/{customer.Int("customerId")}/history");
        history.Int("visits").Should().Be(1);

        var json = await cashier.GetJsonAsync($"bills/{first.Int("billId")}/print?format=json");
        json.Str("invoiceNo").Should().Be(first.Str("invoiceNo"));
        // A reprint is marked COPY and needs bill.reprint, which a cashier gets through a manager PIN.
        var denied = await cashier.GetAsync($"/api/v1/bills/{first.Int("billId")}/print?format=json").ProblemAsync(HttpStatusCode.Forbidden);
        denied.GetProperty("overridable").GetBoolean().Should().BeTrue();
        var manager = await api.SignInAsync("sita.manager");
        var reprint = await manager.GetJsonAsync($"bills/{first.Int("billId")}/print?format=json");
        reprint.GetProperty("isCopy").GetBoolean().Should().BeTrue();
        var escpos = await manager.GetAsync($"/api/v1/bills/{first.Int("billId")}/print?format=escpos");
        escpos.EnsureSuccessStatusCode();
        (await escpos.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        var pdf = await manager.GetAsync($"/api/v1/bills/{first.Int("billId")}/print?format=pdf");
        pdf.EnsureSuccessStatusCode();

        (await cashier.PostRawAsync($"bills/{first.Int("billId")}/email", new { to = "not-an-email" })).IsSuccessStatusCode.Should().BeFalse();
        (await cashier.PostRawAsync($"bills/{first.Int("billId")}/sms", new { phone = "12" })).IsSuccessStatusCode.Should().BeFalse();

        var list = await cashier.GetJsonAsync($"bills?status=Unpaid&pageSize=50");
        Arr(list.GetProperty("items")).Should().Contain(b => b.Int("billId") == equal[2].Int("billId"));
        (await cashier.GetJsonAsync($"bills?search={first.Str("invoiceNo")}")).GetProperty("items").GetArrayLength().Should().BeGreaterThan(0);

        // By-item split on a fresh order: the momo goes on one bill, the tea on another.
        var order2 = await OpenWithItemsAsync(waiter, await FreeTableAsync(waiter), ("Jhol Momo", 1), ("Masala Tea", 1));
        order2 = await waiter.PostJsonAsync($"orders/{order2.Int("orderId")}/kot");
        var groups = Arr(order2.GetProperty("items")).Select(i => new[] { new { orderItemId = i.Int("orderItemId"), quantity = i.Dec("quantity") } }).ToArray();
        var byItem = await cashier.PostJsonAsync($"orders/{order2.Int("orderId")}/bills", new { mode = "ByItem", groups, rowVersion = order2.Str("rowVersion") });
        byItem.GetArrayLength().Should().Be(2);
        Arr(byItem).Select(b => b.Dec("subTotal")).Should().BeEquivalentTo([320m, 90m]);
    }

    [Fact]
    public async Task Requests_without_a_token_or_with_bad_input_get_problem_details()
    {
        var anon = api.CreateClient();
        (await anon.GetAsync("/api/v1/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var waiter = await api.SignInAsync("ram.waiter");
        var problem = await waiter.GetAsync("/api/v1/orders/999999");
        problem.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = JsonDocument.Parse(await problem.Content.ReadAsStringAsync()).RootElement;
        body.TryGetProperty("correlationId", out _).Should().BeTrue();
        (await waiter.PostRawAsync("auth/logout")).IsSuccessStatusCode.Should().BeTrue();
    }
}
