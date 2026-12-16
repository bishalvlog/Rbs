using System.Net;
using System.Text.Json;

namespace Rbs.Tests.Integration;

/// <summary>Opt-in membership, earning on paid bills, redemption, points offers, reversal on void and manual adjustments.</summary>
[Collection(ApiCollection.Name)]
public class LoyaltyTests(ApiFactory api)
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

    /// <summary>A fresh one-line bill on a free table.</summary>
    private static async Task<JsonElement> BillAsync(HttpClient cashier, HttpClient waiter)
    {
        var tableId = Arr(await waiter.GetJsonAsync("tables")).First(t => t.Str("status") == "Available").Int("tableId");
        var itemId = Arr(await waiter.GetJsonAsync("menu/categories")).SelectMany(x => Arr(x.GetProperty("items"))).First(i => i.Str("name") == "Thakali Set").Int("menuItemId");
        var order = await waiter.PostJsonAsync("orders", new { orderType = "DineIn", tableId, guestCount = 2 });
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/items", new { items = new[] { new { menuItemId = itemId, quantity = 2m } }, rowVersion = order.Str("rowVersion") });
        order = await waiter.PostJsonAsync($"orders/{order.Int("orderId")}/kot");
        return (await cashier.PostJsonAsync($"orders/{order.Int("orderId")}/bills", new { mode = "Single", rowVersion = order.Str("rowVersion") }))[0];
    }

    private static Task<JsonElement> PayAsync(HttpClient cashier, JsonElement bill) =>
        cashier.PostJsonAsync($"bills/{bill.Int("billId")}/payments", new { method = "Cash", amount = bill.Dec("balance"), tenderedAmount = bill.Dec("balance") }, Key());

    [Fact]
    public async Task Only_members_earn_and_redeem_and_every_change_is_in_the_history()
    {
        var cashier = await CashierAsync();
        var waiter = await api.SignInAsync("ram.waiter");
        var manager = await api.SignInAsync("sita.manager");
        var settings = await manager.GetJsonAsync("settings/outlet");
        var per100 = settings.Dec("loyaltyPointsPer100");

        // A bill without any customer works as before.
        (await PayAsync(cashier, await BillAsync(cashier, waiter))).Str("status").Should().Be("Paid");

        // A customer who is not a member earns nothing and cannot redeem.
        var guest = await cashier.PostJsonAsync("customers", new { fullName = "Dawa Tamang", phone = "9855500001" });
        guest.GetProperty("isMember").GetBoolean().Should().BeFalse();
        var bill = await BillAsync(cashier, waiter);
        bill = await cashier.PutJsonAsync($"bills/{bill.Int("billId")}/customer", new { customerId = guest.Int("customerId") });
        await manager.PostRawAsync($"bills/{bill.Int("billId")}/discount", new { scope = "Bill", redeemPoints = 5 }).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        await PayAsync(cashier, bill);
        (await cashier.GetJsonAsync($"customers/{guest.Int("customerId")}")).Int("loyaltyPoints").Should().Be(0);
        (await cashier.GetJsonAsync("customers?membersOnly=true&search=9855500001")).GetProperty("items").GetArrayLength().Should().Be(0);

        // Joining is opt-in and idempotent.
        var member = await cashier.PostJsonAsync($"customers/{guest.Int("customerId")}/membership");
        member.GetProperty("isMember").GetBoolean().Should().BeTrue();
        (await cashier.PostJsonAsync($"customers/{guest.Int("customerId")}/membership")).Str("memberSince").Should().Be(member.Str("memberSince"));
        (await cashier.GetJsonAsync("customers?membersOnly=true&search=9855500001")).GetProperty("items").GetArrayLength().Should().Be(1);
        var id = guest.Int("customerId");

        // Manual adjustments need loyalty.adjust and a reason; the balance never goes negative.
        (await cashier.PostRawAsync($"customers/{id}/loyalty-adjustments", new { points = 100, reason = "Welcome bonus" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await manager.PostRawAsync($"customers/{id}/loyalty-adjustments", new { points = 100, reason = "" }).ProblemAsync(HttpStatusCode.BadRequest);
        (await manager.PostJsonAsync($"customers/{id}/loyalty-adjustments", new { points = 100, reason = "Welcome bonus" })).Int("loyaltyPoints").Should().Be(100);
        await manager.PostRawAsync($"customers/{id}/loyalty-adjustments", new { points = -500, reason = "Too much" }).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        // Redeem 20 points and earn on the paid amount.
        bill = await BillAsync(cashier, waiter);
        bill = await cashier.PutJsonAsync($"bills/{bill.Int("billId")}/customer", new { customerId = id });
        bill.GetProperty("customerIsMember").GetBoolean().Should().BeTrue();
        await manager.PostRawAsync($"bills/{bill.Int("billId")}/discount", new { scope = "Bill", redeemPoints = 500 }).ProblemAsync(HttpStatusCode.UnprocessableEntity);
        bill = await manager.PostJsonAsync($"bills/{bill.Int("billId")}/discount", new { scope = "Bill", redeemPoints = 20 });
        bill.Int("loyaltyPointsRedeemed").Should().Be(20);
        var paid = await PayAsync(cashier, bill);
        var earned = (int)Math.Floor(paid.Dec("grandTotal") / 100m * per100);
        (await cashier.GetJsonAsync($"customers/{id}")).Int("loyaltyPoints").Should().Be(100 - 20 + earned);

        var history = await cashier.GetJsonAsync($"customers/{id}/loyalty");
        var rows = Arr(history.GetProperty("items")).ToList();
        rows.Select(r => r.Str("type")).Should().Contain(["Adjusted", "Redeemed", "Earned"]);
        rows.Where(r => r.Str("type") != "Adjusted").Should().OnlyContain(r => r.Str("invoiceNo") == paid.Str("invoiceNo"));
        rows.Should().OnlyContain(r => !string.IsNullOrEmpty(r.Str("createdByName")));
        rows.Sum(r => r.Int("points")).Should().Be(100 - 20 + earned, "the balance always equals the history");
    }

    [Fact]
    public async Task A_points_offer_costs_its_points_and_a_void_gives_them_back()
    {
        var cashier = await CashierAsync();
        var waiter = await api.SignInAsync("ram.waiter");
        var manager = await api.SignInAsync("sita.manager");
        var admin = await api.SignInAsync("admin", "Admin123!");

        var offer = await admin.PostJsonAsync("discounts", new
        {
            name = "Members 10% for 50 points", discountType = "Percentage", value = 10m, minBillAmount = 0m, pointsCost = 50,
            validFrom = DateTime.UtcNow.AddDays(-1).ToString("o"), requiresApproval = false, isActive = true, allOutlets = false,
        });
        offer.Int("pointsCost").Should().Be(50);
        await admin.PostRawAsync("discounts", new
        {
            name = "Item offer", discountType = "Percentage", value = 10m, minBillAmount = 0m, pointsCost = 50, appliesTo = "Items", menuItemIds = new[] { 1 },
            validFrom = DateTime.UtcNow.ToString("o"), requiresApproval = false, isActive = true, allOutlets = false,
        }).ProblemAsync(HttpStatusCode.BadRequest);

        var member = await cashier.PostJsonAsync("customers", new { fullName = "Lhakpa Sherpa", phone = "9855500002" });
        var id = member.Int("customerId");
        await cashier.PostJsonAsync($"customers/{id}/membership");
        await manager.PostJsonAsync($"customers/{id}/loyalty-adjustments", new { points = 40, reason = "Opening balance" });

        var bill = await BillAsync(cashier, waiter);
        bill = await cashier.PutJsonAsync($"bills/{bill.Int("billId")}/customer", new { customerId = id });
        await manager.PostRawAsync($"bills/{bill.Int("billId")}/discount", new { scope = "Bill", discountId = offer.Int("discountId") })
            .ProblemAsync(HttpStatusCode.UnprocessableEntity); // 40 points, the offer needs 50

        await manager.PostJsonAsync($"customers/{id}/loyalty-adjustments", new { points = 20, reason = "Top up" });
        bill = await manager.PostJsonAsync($"bills/{bill.Int("billId")}/discount", new { scope = "Bill", discountId = offer.Int("discountId") });
        bill.Int("offerPointsRedeemed").Should().Be(50);
        bill.Dec("discountAmount").Should().BeGreaterThan(0);
        (await cashier.PutRawAsync($"bills/{bill.Int("billId")}/customer", new { customerId = (int?)null })).IsSuccessStatusCode
            .Should().BeFalse("the member cannot be swapped once the offer is applied");

        var paid = await PayAsync(cashier, bill);
        var afterPay = (await cashier.GetJsonAsync($"customers/{id}")).Int("loyaltyPoints");
        var earned = afterPay - (60 - 50);
        earned.Should().BeGreaterThanOrEqualTo(0);

        // A void reverses everything the bill did to the points.
        if ((await manager.GetAsync("/api/v1/shifts/current")).StatusCode == HttpStatusCode.NoContent)
            await manager.PostJsonAsync("shifts/open", new { openingCash = 0 });
        (await manager.PostJsonAsync($"bills/{paid.Int("billId")}/void", new { reason = "Wrong table" })).Str("status").Should().Be("Void");
        (await cashier.GetJsonAsync($"customers/{id}")).Int("loyaltyPoints").Should().Be(60);
        var rows = Arr((await cashier.GetJsonAsync($"customers/{id}/loyalty")).GetProperty("items")).ToList();
        rows.Should().Contain(r => r.Str("type") == "Reversed" && r.Int("points") == 50 - earned);
        rows.Should().Contain(r => r.Str("type") == "Redeemed" && r.Int("points") == -50);
    }
}
