using System.Net;
using System.Text.Json;

namespace Rbs.Tests.Integration;

/// <summary>
/// Back-office flows through the real API and database: menu, recipes, inventory, purchasing, reservations,
/// customers, outlet administration, users and roles, shifts and reports.
/// </summary>
[Collection(ApiCollection.Name)]
public class BackOfficeTests(ApiFactory api)
{
    private static readonly string Today = DateTime.UtcNow.AddHours(5.75).ToString("yyyy-MM-dd");

    private static IEnumerable<JsonElement> Arr(JsonElement e) => e.EnumerateArray();

    private static async Task<int> StockIdAsync(HttpClient c, string name) =>
        Arr(await c.GetJsonAsync("inventory/items")).First(i => i.Str("name") == name).Int("inventoryItemId");

    private static async Task<JsonElement> MenuItemAsync(HttpClient c, string name) =>
        Arr(await c.GetJsonAsync("menu/categories")).SelectMany(x => Arr(x.GetProperty("items"))).First(i => i.Str("name") == name);

    [Fact]
    public async Task Menu_categories_items_availability_and_recipes_can_be_managed()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        var station = Arr(await admin.GetJsonAsync("kitchen-stations")).First().Int("kitchenStationId");

        var cat = await admin.PostJsonAsync("menu/categories", new { name = "Specials", sortOrder = 99, isActive = true });
        var catId = cat.Int("categoryId");
        cat = await admin.PutJsonAsync($"menu/categories/{catId}", new { name = "Chef specials", sortOrder = 99, isActive = true });
        cat.Str("name").Should().Be("Chef specials");

        var item = await admin.PostJsonAsync("menu/items", new
        {
            categoryId = catId, code = "901", name = "Yak Cheese Momo", price = 450m, kitchenStationId = station,
            isVeg = true, isServiceChargeable = true, isAvailable = true, sortOrder = 1,
        });
        var itemId = item.Int("menuItemId");
        (await admin.PostRawAsync("menu/items", new
        {
            categoryId = catId, code = "901", name = "Duplicate code", price = 1m, kitchenStationId = station,
            isVeg = true, isServiceChargeable = true, isAvailable = true, sortOrder = 2,
        })).IsSuccessStatusCode.Should().BeFalse("item codes are unique");

        item = await admin.PutJsonAsync($"menu/items/{itemId}", new
        {
            categoryId = catId, code = "901", name = "Yak Cheese Momo", price = 480m, kitchenStationId = station,
            isVeg = true, isServiceChargeable = true, isAvailable = true, sortOrder = 1,
        });
        item.Dec("price").Should().Be(480m);
        (await admin.GetJsonAsync($"menu/items/{itemId}")).Str("code").Should().Be("901");

        (await admin.PatchRawAsync($"menu/items/{itemId}/availability", new { isAvailable = false })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.GetJsonAsync($"menu/items/{itemId}")).GetProperty("isAvailable").GetBoolean().Should().BeFalse();

        var flour = await StockIdAsync(admin, "Flour");
        var paneer = await StockIdAsync(admin, "Paneer");
        var recipe = await admin.PutJsonAsync($"menu/items/{itemId}/recipe", new
        {
            lines = new[] { new { inventoryItemId = flour, quantityPerServing = 0.1m }, new { inventoryItemId = paneer, quantityPerServing = 0.05m } },
        });
        recipe.GetProperty("lines").GetArrayLength().Should().Be(2);
        recipe.Dec("costPerPlate").Should().Be(Arr(recipe.GetProperty("lines")).Sum(l => l.Dec("lineCost")));
        (await admin.GetJsonAsync($"menu/items/{itemId}/recipe")).Dec("costPerPlate").Should().Be(recipe.Dec("costPerPlate"));

        var second = await admin.PostJsonAsync("menu/items", new
        {
            categoryId = catId, code = "902", name = "Butter Tea", price = 150m, kitchenStationId = station,
            isVeg = true, isServiceChargeable = false, isAvailable = true, sortOrder = 2,
        });
        (await admin.PutRawAsync("menu/items/order", new { ids = new[] { second.Int("menuItemId"), itemId } })).IsSuccessStatusCode.Should().BeTrue();
        var reordered = Arr((await admin.GetJsonAsync("menu/categories"))).First(c => c.Int("categoryId") == catId);
        reordered.GetProperty("items")[0].Str("code").Should().Be("902");

        var cats = Arr(await admin.GetJsonAsync("menu/categories")).Select(c => c.Int("categoryId")).ToArray();
        (await admin.PutRawAsync("menu/categories/order", new { ids = cats.Reverse().ToArray() })).IsSuccessStatusCode.Should().BeTrue();

        (await admin.DeleteRawAsync($"menu/categories/{catId}")).IsSuccessStatusCode.Should().BeFalse("a category with items cannot be deleted");
        (await admin.DeleteRawAsync($"menu/items/{second.Int("menuItemId")}")).IsSuccessStatusCode.Should().BeTrue();
        (await admin.DeleteRawAsync($"menu/items/{itemId}")).IsSuccessStatusCode.Should().BeTrue();
        (await admin.DeleteRawAsync($"menu/categories/{catId}")).IsSuccessStatusCode.Should().BeTrue();
    }

    [Fact]
    public async Task Inventory_items_adjustments_and_wastage_update_stock()
    {
        var store = await api.SignInAsync("store");
        var item = await store.PostJsonAsync("inventory/items", new { name = "Cheese", unit = "kg", reorderLevel = 2m, averageCost = 800m, openingStock = 5m });
        var id = item.Int("inventoryItemId");
        item.Dec("currentStock").Should().Be(5m);

        item = await store.PutJsonAsync($"inventory/items/{id}", new { name = "Mozzarella", unit = "kg", reorderLevel = 3m, averageCost = 800m, rowVersion = item.Str("rowVersion") });
        item.Str("name").Should().Be("Mozzarella");

        await store.PostJsonAsync("stock/adjustments", new { inventoryItemId = id, type = "Wastage", quantity = 1.5m, reason = "Mould" });
        await store.PostJsonAsync("stock/adjustments", new { inventoryItemId = id, type = "Adjustment", quantity = -1m, reason = "Stock count" });
        var after = await store.GetJsonAsync($"inventory/items/{id}");
        after.Dec("currentStock").Should().Be(2.5m);
        after.GetProperty("isLow").GetBoolean().Should().BeTrue();
        Arr(await store.GetJsonAsync("inventory/items?lowOnly=true")).Should().Contain(i => i.Int("inventoryItemId") == id);
        Arr(await store.GetJsonAsync("inventory/items?search=mozz")).Should().ContainSingle();

        var txns = await store.GetJsonAsync($"stock/transactions?itemId={id}&pageSize=50");
        Arr(txns.GetProperty("items")).Select(t => t.Str("txnType")).Should().Contain(["Wastage", "Adjustment"]);
        (await store.GetJsonAsync($"stock/transactions?itemId={id}&type=Wastage")).GetProperty("items").GetArrayLength().Should().Be(1);

        await store.PostRawAsync("stock/adjustments", new { inventoryItemId = id, type = "Wastage", quantity = -1m, reason = "x" })
            .ProblemAsync(HttpStatusCode.BadRequest);
        (await store.PostRawAsync("stock/adjustments", new { inventoryItemId = id, type = "Adjustment", quantity = -100m, reason = "Too much" }))
            .IsSuccessStatusCode.Should().BeFalse("stock cannot go below zero");
        (await store.PutRawAsync($"inventory/items/{id}", new { name = "Mozzarella", unit = "kg", reorderLevel = 3m, averageCost = 800m, rowVersion = item.Str("rowVersion") }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the row version is stale after the adjustments");
    }

    [Fact]
    public async Task Purchase_orders_are_placed_received_in_part_and_closed()
    {
        var store = await api.SignInAsync("store");
        var supplier = await store.PostJsonAsync("suppliers", new { name = "Himalayan Traders", phone = "9800000000", panVatNo = "301234567", isActive = true, allOutlets = false });
        var supplierId = supplier.Int("supplierId");
        (await store.PutJsonAsync($"suppliers/{supplierId}", new { name = "Himalayan Traders Pvt Ltd", isActive = true, allOutlets = true })).Str("name").Should().EndWith("Pvt Ltd");
        Arr(await store.GetJsonAsync("suppliers")).Should().Contain(s => s.Int("supplierId") == supplierId);

        var rice = await StockIdAsync(store, "Rice");
        var milk = await StockIdAsync(store, "Milk");
        var riceBefore = (await store.GetJsonAsync($"inventory/items/{rice}")).Dec("currentStock");

        var draft = await store.PostJsonAsync("purchase-orders", new
        {
            supplierId, orderDate = Today, items = new[] { new { inventoryItemId = rice, quantity = 20m, unitCost = 150m } }, placeOrder = false,
        });
        draft.Str("status").Should().Be("Draft");
        var poId = draft.Int("purchaseOrderId");
        draft = await store.PutJsonAsync($"purchase-orders/{poId}", new
        {
            supplierId, orderDate = Today,
            items = new[] { new { inventoryItemId = rice, quantity = 20m, unitCost = 150m }, new { inventoryItemId = milk, quantity = 10m, unitCost = 110m } },
            placeOrder = false,
        });
        draft.Dec("totalAmount").Should().Be(20 * 150m + 10 * 110m);

        var placed = await store.PostJsonAsync($"purchase-orders/{poId}/place");
        placed.Str("status").Should().Be("Ordered");
        var riceLine = Arr(placed.GetProperty("items")).First(i => i.Int("inventoryItemId") == rice).Int("poItemId");

        var partial = await store.PostJsonAsync($"purchase-orders/{poId}/receive", new
        {
            lines = new[] { new { poItemId = riceLine, quantity = 12m, unitCost = 160m } }, supplierInvoiceNo = "HT-0091", vatAmount = 249.6m,
        });
        partial.Str("status").Should().Be("PartiallyReceived");
        (await store.GetJsonAsync($"inventory/items/{rice}")).Dec("currentStock").Should().Be(riceBefore + 12m);

        (await store.PostRawAsync($"purchase-orders/{poId}/receive", new { lines = new[] { new { poItemId = riceLine, quantity = 50m } } }))
            .IsSuccessStatusCode.Should().BeFalse("more than ordered cannot be received");

        // Closing short marks the order received with what arrived.
        var closed = await store.PostJsonAsync($"purchase-orders/{poId}/close");
        closed.Str("status").Should().Be("Received");
        Arr(await store.GetJsonAsync("purchase-orders?status=Received")).Should().Contain(p => p.Int("purchaseOrderId") == poId);
        (await store.GetJsonAsync($"purchase-orders/{poId}")).Str("supplierInvoiceNo").Should().Be("HT-0091");

        var other = await store.PostJsonAsync("purchase-orders", new
        {
            supplierId, orderDate = Today, items = new[] { new { inventoryItemId = milk, quantity = 5m, unitCost = 110m } }, placeOrder = true,
        });
        (await store.PostJsonAsync($"purchase-orders/{other.Int("purchaseOrderId")}/cancel")).Str("status").Should().Be("Cancelled");
        (await store.PostRawAsync($"purchase-orders/{other.Int("purchaseOrderId")}/place")).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Reservations_take_deposits_detect_clashes_and_refund_on_cancel()
    {
        var manager = await api.SignInAsync("sita.manager");
        var customer = await manager.PostJsonAsync("customers", new { fullName = "Anita Gurung", phone = "9811111111", email = "anita@example.com" });
        var table = Arr(await manager.GetJsonAsync("tables")).First(t => t.Str("tableNo") == "P1").Int("tableId");
        var when = DateTime.UtcNow.Date.AddDays(3).AddHours(13).ToString("o");

        var booking = await manager.PostJsonAsync("reservations", new
        {
            customerId = customer.Int("customerId"), tableId = table, reservedFor = when, partySize = 4, notes = "Birthday",
            advanceAmount = 1000m, depositMethod = "Cash",
        });
        booking.Str("status").Should().Be("Booked");
        booking.Dec("advanceAmount").Should().Be(1000m);

        await manager.PostRawAsync("reservations", new
        {
            customerId = customer.Int("customerId"), tableId = table, reservedFor = when, partySize = 2, advanceAmount = 0m,
        }).ProblemAsync(HttpStatusCode.Conflict);

        var id = booking.Int("reservationId");
        var edited = await manager.PutJsonAsync($"reservations/{id}", new
        {
            customerId = customer.Int("customerId"), tableId = table, reservedFor = when, partySize = 3, advanceAmount = 1500m, depositMethod = "Card", depositReference = "APR-77",
        });
        edited.Int("partySize").Should().Be(3);
        edited.Dec("advanceAmount").Should().Be(1500m);
        (await manager.PutRawAsync($"reservations/{id}", new { customerId = customer.Int("customerId"), tableId = table, reservedFor = when, partySize = 3, advanceAmount = 500m }))
            .IsSuccessStatusCode.Should().BeFalse("a deposit is only reduced by cancelling with a refund");

        var date = DateTime.UtcNow.Date.AddDays(3).ToString("yyyy-MM-dd");
        Arr(await manager.GetJsonAsync($"reservations?date={date}")).Should().Contain(r => r.Int("reservationId") == id);
        (await manager.GetJsonAsync($"reservations/{id}")).Str("customerName").Should().Be("Anita Gurung");

        (await manager.DeleteRawAsync($"reservations/{id}?refundDeposit=true")).IsSuccessStatusCode.Should().BeTrue();
        (await manager.GetJsonAsync($"reservations/{id}")).Str("status").Should().Be("Cancelled");
        (await manager.DeleteRawAsync($"reservations/{id}")).IsSuccessStatusCode.Should().BeFalse();

        await manager.PostRawAsync("reservations", new
        {
            customerId = customer.Int("customerId"), reservedFor = DateTime.UtcNow.AddDays(-1).ToString("o"), partySize = 2, advanceAmount = 0m,
        }).ProblemAsync(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Customers_are_searchable_and_keep_credit_and_history()
    {
        var cashier = await api.SignInAsync("hari.cashier");
        var created = await cashier.PostJsonAsync("customers", new { fullName = "Bikram Lama", phone = "9822222222", panNo = "609876543" });
        var id = created.Int("customerId");
        (await cashier.PostRawAsync("customers", new { fullName = "Someone Else", phone = "9822222222" })).IsSuccessStatusCode.Should().BeFalse("phone numbers are unique");

        var updated = await cashier.PutJsonAsync($"customers/{id}", new { fullName = "Bikram Lama", phone = "9822222222", panNo = "609876543", address = "Patan", dateOfBirth = "1990-04-14" });
        updated.Str("address").Should().Be("Patan");
        (await cashier.GetJsonAsync("customers?search=bikram")).GetProperty("items").GetArrayLength().Should().Be(1);
        (await cashier.GetJsonAsync($"customers/{id}")).Str("panNo").Should().Be("609876543");

        var history = await cashier.GetJsonAsync($"customers/{id}/history");
        history.Int("visits").Should().Be(0);
        (await cashier.PostRawAsync($"customers/{id}/credit-settlements", new { amount = 100m, method = "Cash" }))
            .IsSuccessStatusCode.Should().BeFalse("there is no credit to settle");
        await cashier.PostRawAsync("customers", new { fullName = "", phone = "12" }).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Outlet_settings_stations_printers_taxes_tables_and_discounts_are_editable()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        var settings = await admin.GetJsonAsync("settings/outlet");
        settings.Str("currentFiscalYear").Should().MatchRegex(@"^\d{4}/\d{2}$");
        var saved = await admin.PutJsonAsync("settings/outlet", new
        {
            name = settings.Str("name"), address = "Thamel, Kathmandu", phone = "01-4700000", panVatNo = "300000001",
            vatRate = settings.Dec("vatRate"), serviceChargeRate = settings.Dec("serviceChargeRate"), receiptHeader = "Welcome", receiptFooter = "Thank you",
            discountApprovalLimitPct = 15m, reservationSlotMinutes = 90, noShowAfterMinutes = 20, loyaltyPointsPer100 = 1m, loyaltyPointValue = 1m,
            kotAmberMinutes = 10, kotRedMinutes = 20,
        });
        saved.Int("reservationSlotMinutes").Should().Be(90);
        await admin.PutRawAsync("settings/outlet", new
        {
            name = "x", vatRate = 13m, serviceChargeRate = 10m, discountApprovalLimitPct = 10m, reservationSlotMinutes = 90, noShowAfterMinutes = 20,
            loyaltyPointsPer100 = 1m, loyaltyPointValue = 1m, kotAmberMinutes = 30, kotRedMinutes = 20,
        }).ProblemAsync(HttpStatusCode.BadRequest);

        var station = await admin.PostJsonAsync("kitchen-stations", new { code = "PIZ", name = "Pizza oven", isActive = true });
        (await admin.PutJsonAsync($"kitchen-stations/{station.Int("kitchenStationId")}", new { code = "PIZ", name = "Wood-fired oven", isActive = true })).Str("name").Should().Be("Wood-fired oven");
        Arr(await admin.GetJsonAsync("kitchen-stations/active")).Should().Contain(s => s.Str("code") == "PIZ");

        var printer = await admin.PostJsonAsync("printers", new { name = "Oven printer", address = "192.168.1.50", kitchenStationId = station.Int("kitchenStationId"), paperWidthMm = 80, isActive = true });
        (await admin.PutJsonAsync($"printers/{printer.Int("printerId")}", new { name = "Oven printer", address = "192.168.1.51", paperWidthMm = 58, isActive = true })).Int("paperWidthMm").Should().Be(58);
        Arr(await admin.GetJsonAsync("printers")).Should().Contain(p => p.Int("printerId") == printer.Int("printerId"));
        (await admin.DeleteRawAsync($"printers/{printer.Int("printerId")}")).IsSuccessStatusCode.Should().BeTrue();

        var tax = await admin.PostJsonAsync("taxes", new { name = "Luxury tax", rate = 5m, isInclusive = false, effectiveFrom = Today, isActive = true });
        (await admin.PutJsonAsync($"taxes/{tax.Int("taxId")}", new { name = "Luxury tax", rate = 5m, isInclusive = false, effectiveFrom = Today, isActive = false })).GetProperty("isActive").GetBoolean().Should().BeFalse();
        Arr(await admin.GetJsonAsync("taxes")).Should().Contain(t => t.Str("name") == "Luxury tax");

        var table = await admin.PostJsonAsync("tables", new { tableNo = "G1", area = "Garden", capacity = 4, sortOrder = 1 });
        (await admin.PutJsonAsync($"tables/{table.Int("tableId")}", new { tableNo = "G1", area = "Garden", capacity = 6, sortOrder = 1 })).Int("capacity").Should().Be(6);
        (await admin.PostRawAsync("tables", new { tableNo = "G1", area = "Garden", capacity = 4, sortOrder = 2 })).IsSuccessStatusCode.Should().BeFalse("table numbers are unique");
        (await admin.PatchRawAsync($"tables/{table.Int("tableId")}/status", new { status = "Cleaning" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Arr(await admin.GetJsonAsync("tables")).First(t => t.Int("tableId") == table.Int("tableId")).Str("status").Should().Be("Cleaning");
        (await admin.PatchRawAsync($"tables/{table.Int("tableId")}/status", new { status = "Available" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.DeleteRawAsync($"tables/{table.Int("tableId")}")).IsSuccessStatusCode.Should().BeTrue();

        var discount = await admin.PostJsonAsync("discounts", new
        {
            name = "Happy hour", code = "HAPPY10", discountType = "Percentage", value = 10m, minBillAmount = 500m, maxDiscountAmount = 300m,
            validFrom = DateTime.UtcNow.AddDays(-1).ToString("o"), requiresApproval = false, isActive = true, allOutlets = false,
        });
        (await admin.PutJsonAsync($"discounts/{discount.Int("discountId")}", new
        {
            name = "Happy hour", code = "HAPPY10", discountType = "Percentage", value = 12m, minBillAmount = 500m, maxDiscountAmount = 300m,
            validFrom = DateTime.UtcNow.AddDays(-1).ToString("o"), requiresApproval = false, isActive = true, allOutlets = true,
        })).Dec("value").Should().Be(12m);
        Arr(await admin.GetJsonAsync("discounts?activeOnly=true")).Should().Contain(d => d.Str("code") == "HAPPY10");
        await admin.PostRawAsync("discounts", new
        {
            name = "Too much", discountType = "Percentage", value = 150m, minBillAmount = 0m, validFrom = DateTime.UtcNow.ToString("o"),
            requiresApproval = false, isActive = true, allOutlets = false,
        }).ProblemAsync(HttpStatusCode.BadRequest);

        var outlet = await admin.PostJsonAsync("outlets", new { name = "Lakeside", address = "Pokhara" });
        outlet.Str("name").Should().Be("Lakeside");
    }

    [Fact]
    public async Task Users_roles_staff_and_pins_are_managed_by_admins()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        var permissions = Arr(await admin.GetJsonAsync("permissions")).Select(p => p.Str("code")).ToList();
        permissions.Should().Contain(["bill.void", "user.manage"]);

        var role = await admin.PostJsonAsync("roles", new { name = "Host", description = "Front desk", permissions = new[] { "table.view", "reservation.manage" } });
        var roleId = role.Int("roleId");
        (await admin.PutJsonAsync($"roles/{roleId}", new { name = "Host", permissions = new[] { "table.view", "reservation.manage", "customer.view" } }))
            .GetProperty("permissions").GetArrayLength().Should().Be(3);
        var adminRole = Arr(await admin.GetJsonAsync("roles")).First(r => r.Str("name") == "Admin");
        await admin.PutRawAsync($"roles/{adminRole.Int("roleId")}", new { name = "Admin", permissions = new[] { "table.view" } })
            .ProblemAsync(HttpStatusCode.UnprocessableEntity);

        var staff = await admin.PostJsonAsync("staff", new { fullName = "Maya Tamang", designation = "Host", phone = "9833333333", joinDate = Today, isActive = true });
        (await admin.PutJsonAsync($"staff/{staff.Int("staffId")}", new { fullName = "Maya Tamang", designation = "Senior host", isActive = true })).Str("designation").Should().Be("Senior host");
        Arr(await admin.GetJsonAsync("staff")).Should().Contain(s => s.Int("staffId") == staff.Int("staffId"));

        var user = await admin.PostJsonAsync("users", new { username = "maya.host", roleId, staffId = staff.Int("staffId"), password = "Password1", pin = "7788" });
        var userId = user.Int("userId");
        user.GetProperty("hasPin").GetBoolean().Should().BeTrue();
        (await admin.PostRawAsync("users", new { username = "maya.host", roleId, password = "Password1" })).IsSuccessStatusCode.Should().BeFalse("usernames are unique");
        await admin.PostRawAsync("users", new { username = "weak", roleId, password = "short" }).ProblemAsync(HttpStatusCode.BadRequest);

        var host = await api.SignInAsync("maya.host");
        var me = await host.GetJsonAsync("auth/me");
        me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).Should().Contain("customer.view");
        (await host.GetAsync("/api/v1/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PostRawAsync($"users/{userId}/pin", new { pin = "4455" })).IsSuccessStatusCode.Should().BeTrue();
        (await admin.PostRawAsync($"users/{userId}/reset-password", new { temporaryPassword = "Temp1234" })).IsSuccessStatusCode.Should().BeTrue();
        var temp = await api.SignInAsync("maya.host", "Temp1234");
        (await temp.GetJsonAsync("auth/me")).GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
        (await temp.PostRawAsync("auth/change-password", new { currentPassword = "Temp1234", newPassword = "NewPass99" })).IsSuccessStatusCode.Should().BeTrue();
        (await temp.PostRawAsync("auth/change-pin", new { currentPassword = "NewPass99", newPin = "5566" })).IsSuccessStatusCode.Should().BeTrue();

        var pinUsers = Arr(await admin.GetJsonAsync($"auth/pin-users?outletId={me.Int("outletId")}"));
        pinUsers.Should().Contain(u => u.Int("userId") == userId);
        var anon = api.CreateClient();
        (await anon.PostRawAsync("auth/pin-login", new { userId, pin = "5566" })).IsSuccessStatusCode.Should().BeTrue();

        (await admin.PostRawAsync($"users/{userId}/sign-out-everywhere")).IsSuccessStatusCode.Should().BeTrue();
        var deactivated = await admin.PutJsonAsync($"users/{userId}", new { roleId, staffId = staff.Int("staffId"), isActive = false });
        deactivated.GetProperty("isActive").GetBoolean().Should().BeFalse();
        (await anon.PostRawAsync("auth/login", new { username = "maya.host", password = "NewPass99" })).IsSuccessStatusCode.Should().BeFalse();
        Arr(await admin.GetJsonAsync("users")).Should().Contain(u => u.Int("userId") == userId);
        (await admin.GetJsonAsync($"users/{userId}")).Str("username").Should().Be("maya.host");

        var logs = await admin.GetJsonAsync("audit-logs?entity=User&pageSize=50");
        logs.GetProperty("items").GetArrayLength().Should().BeGreaterThan(0);
        Arr(await admin.GetJsonAsync("audit-logs/actions")).Should().NotBeEmpty();
        Arr(await admin.GetJsonAsync("audit-logs/entities")).Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_shift_opens_reports_and_closes_with_a_cash_count()
    {
        var admin = await api.SignInAsync("admin", "Admin123!");
        if ((await admin.GetAsync("/api/v1/shifts/current")).StatusCode == HttpStatusCode.NoContent)
            await admin.PostJsonAsync("shifts/open", new { openingCash = 2000m });
        (await admin.PostRawAsync("shifts/open", new { openingCash = 1m })).IsSuccessStatusCode.Should().BeFalse("one open shift per cashier");

        var shift = await admin.GetJsonAsync("shifts/current");
        var id = shift.Int("shiftId");
        var x = await admin.GetJsonAsync($"shifts/{id}/report?type=X");
        x.Str("type").Should().Be("X");
        (await admin.GetAsync($"/api/v1/shifts/{id}/report?type=Z")).IsSuccessStatusCode.Should().BeFalse("Z comes after closing");

        var z = await admin.PostJsonAsync($"shifts/{id}/close", new { counted = new[] { new { method = "Cash", amount = 1990m } } });
        z.Str("type").Should().Be("Z");
        (await admin.GetJsonAsync($"shifts/{id}/report?type=Z")).Int("shiftId").Should().Be(id);
        (await admin.PostRawAsync($"shifts/{id}/close", new { counted = Array.Empty<object>() })).IsSuccessStatusCode.Should().BeFalse();
        Arr(await admin.GetJsonAsync($"shifts?from={Today}&to={Today}")).Should().Contain(s => s.Int("shiftId") == id && s.Str("status") == "Closed");
    }

    [Fact]
    public async Task Every_report_runs_and_exports()
    {
        var manager = await api.SignInAsync("sita.manager");
        var catalog = await manager.GetJsonAsync("reports/catalog");
        var keys = catalog.EnumerateObject().Select(p => p.Name).ToList();
        keys.Should().Contain(["daily-sales", "sales-vat-register", "stock-current", "consumption-vs-sales"]);

        var month = await CurrentBsMonthAsync(manager);
        foreach (var key in keys)
        {
            var query = key.EndsWith("vat-register") ? $"month={month}" : key == "stock-current" ? "" : $"from={Today}&to={Today}";
            var report = await manager.GetJsonAsync($"reports/{key}?{query}");
            report.Str("key").Should().Be(key);
            report.GetProperty("columns").GetArrayLength().Should().BeGreaterThan(0, key);
        }

        var pdf = await manager.GetAsync($"/api/v1/reports/daily-sales/export?format=pdf&from={Today}&to={Today}");
        pdf.EnsureSuccessStatusCode();
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var xlsx = await manager.GetAsync($"/api/v1/reports/item-sales/export?format=xlsx&from={Today}&to={Today}");
        xlsx.EnsureSuccessStatusCode();
        (await xlsx.Content.ReadAsByteArrayAsync()).Take(2).Should().Equal((byte)'P', (byte)'K');

        (await manager.GetAsync("/api/v1/reports/no-such-report")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await manager.GetAsync($"/api/v1/reports/sales-vat-register?month=2083-13")).IsSuccessStatusCode.Should().BeFalse();
        (await manager.GetJsonAsync($"reports/sales?from={Today}&to={Today}")).ValueKind.Should().NotBe(JsonValueKind.Undefined);
        (await manager.GetJsonAsync($"reports/vat-register?month={month}")).ValueKind.Should().NotBe(JsonValueKind.Undefined);
        (await manager.GetJsonAsync($"dashboard/summary?date={Today}")).Int("totalTables").Should().BeGreaterThan(0);
    }

    private static async Task<string> CurrentBsMonthAsync(HttpClient c)
    {
        var fy = (await c.GetJsonAsync("settings/outlet")).Str("currentFiscalYear"); // e.g. 2083/84
        var start = int.Parse(fy[..4]);
        // Shrawan (month 4) to Chaitra is in the first BS year of the fiscal year; any month of it works for a smoke test.
        return $"{start}-04";
    }
}
