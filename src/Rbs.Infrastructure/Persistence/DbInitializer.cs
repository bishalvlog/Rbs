using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Entities;
using Rbs.Domain.Enums;
using Rbs.Infrastructure.Tenancy;

namespace Rbs.Infrastructure.Persistence;

public sealed class DbInitializer(
    RbsDbContext db, IPasswordService passwords, IConfiguration config, TenantContext tenant, TenantStore tenants, ILogger<DbInitializer> log)
{
    /// <summary>Tenant setting that loads the demo restaurant into a client database (Multi mode; Single mode uses Seed:DemoData).</summary>
    public const string DemoDataSetting = "seed.demoData";

    private bool DemoData => tenants.IsMulti
        ? string.Equals(tenant.Setting(DemoDataSetting), "true", StringComparison.OrdinalIgnoreCase)
        : config.GetValue<bool>("Seed:DemoData");

    public const string SuperAdminRole = "Admin";

    /// <summary>Roles created on a database's first run. Admin needs no list: it always has every permission.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> RolePermissions = new Dictionary<string, string[]>
    {
        [SuperAdminRole] = [],
        ["Manager"] =
        [
            Perm.TableView, Perm.ReservationManage, Perm.MenuView, Perm.MenuManage, Perm.OrderCreate, Perm.OrderVoid, Perm.KotUpdate,
            Perm.BillCreate, Perm.BillVoid, Perm.BillRefund, Perm.BillPrint, Perm.BillReprint, Perm.DiscountApply, Perm.DiscountApprove,
            Perm.PaymentCreate, Perm.ShiftManage, Perm.StaffManage, Perm.CustomerView, Perm.StockView, Perm.StockAdjust, Perm.PurchaseManage,
            Perm.ReportView,
        ],
        ["Cashier"] = [Perm.TableView, Perm.MenuView, Perm.OrderCreate, Perm.BillCreate, Perm.BillPrint, Perm.DiscountApply, Perm.PaymentCreate,
            Perm.ShiftManage, Perm.CustomerView, Perm.ReservationManage],
        ["Waiter"] = [Perm.TableView, Perm.MenuView, Perm.OrderCreate, Perm.CustomerView, Perm.ReservationManage],
        ["Kitchen"] = [Perm.KotUpdate, Perm.MenuView],
        ["Storekeeper"] = [Perm.StockView, Perm.StockAdjust, Perm.PurchaseManage, Perm.MenuView],
    };

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (db.Database.IsRelational()) await db.Database.MigrateAsync(ct);
        await SeedReferenceDataAsync(ct);
        if (DemoData) await SeedDemoDataAsync(ct);
    }

    private async Task SeedReferenceDataAsync(CancellationToken ct)
    {
        var existing = await db.Permissions.ToDictionaryAsync(p => p.Code, ct);
        foreach (var (code, description) in Perm.Descriptions)
        {
            if (!existing.TryGetValue(code, out var permission)) db.Permissions.Add(new Permission { Code = code, Description = description });
            else if (permission.Description != description) permission.Description = description; // the code owns the wording
        }
        await db.SaveChangesAsync(ct);
        var perms = await db.Permissions.ToDictionaryAsync(p => p.Code, ct);

        // Built-in roles are a starting point, created on the first run only: after that roles are managed at runtime, so a
        // renamed or deleted role must not come back on restart.
        if (!await db.Roles.IgnoreQueryFilters().AnyAsync(ct))
        {
            foreach (var (name, codes) in RolePermissions.Where(r => r.Key != SuperAdminRole))
            {
                var role = new Role { Name = name, Description = $"{name} (built-in)" };
                foreach (var c in codes) role.RolePermissions.Add(new RolePermission { PermissionId = perms[c].PermissionId });
                db.Roles.Add(role);
            }
        }
        // There is always exactly one Admin role, holding every permission (existing databases: the role named Admin).
        if (!await db.Roles.AnyAsync(r => r.IsSuperAdmin, ct))
        {
            var admin = await db.Roles.FirstOrDefaultAsync(r => r.Name == SuperAdminRole, ct);
            if (admin is null) db.Roles.Add(new Role { Name = SuperAdminRole, Description = "Full access to everything (built-in)", IsSuperAdmin = true });
            else admin.IsSuperAdmin = true;
        }
        await db.SaveChangesAsync(ct);

        if (!await db.Outlets.AnyAsync(ct))
        {
            db.Outlets.Add(new Outlet
            {
                Name = tenants.IsMulti ? tenant.TenantName : config["Seed:OutletName"] ?? "Main outlet", Address = "Kathmandu", PanVatNo = config["Seed:PanVatNo"] ?? "600000001",
                Settings = new OutletSettings { ReceiptHeader = "Thank you for visiting", ReceiptFooter = "Prices include 10% service charge and 13% VAT." },
            });
            await db.SaveChangesAsync(ct);
        }
        if (!await db.Taxes.AnyAsync(ct))
        {
            db.Taxes.Add(new Tax { Name = "VAT", Rate = 13m, EffectiveFrom = new DateOnly(2000, 1, 1), IsActive = true });
            await db.SaveChangesAsync(ct);
        }
        if (!await db.Users.IgnoreQueryFilters().AnyAsync(ct))
        {
            // Multi mode: every client gets its own one-time password, so knowing one client's never opens another's
            string password;
            if (tenants.IsMulti)
                password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('/', 'x').Replace('+', 'y');
            else if (string.IsNullOrWhiteSpace(password = config["Seed:AdminPassword"] ?? ""))
                throw new InvalidOperationException("Set Seed:AdminPassword (environment variable Seed__AdminPassword) to create the first admin.");
            var outlet = await db.Outlets.OrderBy(o => o.OutletId).FirstAsync(ct);
            var admin = new User
            {
                Username = "admin", OutletId = outlet.OutletId, RoleId = (await db.Roles.FirstAsync(r => r.IsSuperAdmin, ct)).RoleId,
                MustChangePassword = tenants.IsMulti || !DemoData,
            };
            admin.PasswordHash = passwords.Hash(admin, password);
            db.Users.Add(admin);
            await db.SaveChangesAsync(ct);
            if (tenants.IsMulti)
                log.LogWarning("Created admin user 'admin' for tenant {Tenant} with one-time password {Password}. It must be changed at first sign-in.",
                    tenant.TenantCode, password);
            else
                log.LogInformation("Created the first admin user 'admin'.");
        }
    }

    /// <summary>Sample data matching the mockups: tables, menu with recipes, stock, staff logins with PINs, a supplier and discounts.</summary>
    private async Task SeedDemoDataAsync(CancellationToken ct)
    {
        var outlet = await db.Outlets.OrderBy(o => o.OutletId).FirstAsync(ct);
        if (await db.Tables.AnyAsync(t => t.OutletId == outlet.OutletId, ct)) return;
        var demoPassword = config["Seed:DemoPassword"] ?? "Password1";
        var vat = await db.Taxes.FirstAsync(ct);

        var kitchen = new KitchenStation { OutletId = outlet.OutletId, Code = "kitchen", Name = "Main kitchen" };
        var tandoor = new KitchenStation { OutletId = outlet.OutletId, Code = "tandoor", Name = "Tandoor" };
        var bar = new KitchenStation { OutletId = outlet.OutletId, Code = "bar", Name = "Bar" };
        db.KitchenStations.AddRange(kitchen, tandoor, bar);

        var areas = new (string Area, string Prefix, int Count)[] { ("Main Hall", "T", 8), ("Terrace", "R", 6), ("Private", "P", 2) };
        foreach (var (area, prefix, count) in areas)
            for (var i = 1; i <= count; i++)
                db.Tables.Add(new DiningTable { OutletId = outlet.OutletId, TableNo = $"{prefix}{i}", Area = area, Capacity = (byte)(i % 3 == 0 ? 6 : 4), SortOrder = i, Status = TableStatus.Available });
        await db.SaveChangesAsync(ct);

        InventoryItem Inv(string name, string unit, decimal stock, decimal reorder, decimal cost)
        {
            var item = new InventoryItem { OutletId = outlet.OutletId, Name = name, Unit = unit, CurrentStock = stock, ReorderLevel = reorder, AverageCost = cost };
            db.InventoryItems.Add(item);
            return item;
        }
        var chicken = Inv("Chicken", "kg", 25, 5, 520);
        var flour = Inv("Flour", "kg", 40, 10, 95);
        var buff = Inv("Buff mince", "kg", 12, 4, 480);
        var paneer = Inv("Paneer", "kg", 6, 2, 900);
        var rice = Inv("Rice", "kg", 50, 10, 140);
        var tea = Inv("Tea leaves", "kg", 3, 1, 1200);
        var milk = Inv("Milk", "ltr", 20, 5, 110);
        var coke = Inv("Coke 250ml", "pcs", 48, 24, 45);
        await db.SaveChangesAsync(ct);

        var cats = new Dictionary<string, MenuCategory>();
        var order = 0;
        foreach (var name in new[] { "Momo", "Starters", "Thakali", "Mains", "Drinks", "Desserts", "Bar" })
        {
            var c = new MenuCategory { OutletId = outlet.OutletId, Name = name, SortOrder = order++ };
            db.MenuCategories.Add(c);
            cats[name] = c;
        }
        await db.SaveChangesAsync(ct);

        MenuItem Item(string code, string name, string cat, decimal price, KitchenStation st, bool veg, bool sc = true, bool taxed = true)
        {
            var m = new MenuItem
            {
                Code = code, Name = name, CategoryId = cats[cat].CategoryId, Price = price, KitchenStationId = st.KitchenStationId, IsVeg = veg,
                IsServiceChargeable = sc, TaxId = taxed ? vat.TaxId : null, IsAvailable = true, SortOrder = int.Parse(code) % 100,
            };
            db.MenuItems.Add(m);
            return m;
        }
        var chickenMomo = Item("101", "Chicken Momo", "Momo", 280, kitchen, false);
        var vegMomo = Item("102", "Veg Momo", "Momo", 220, kitchen, true);
        var jholMomo = Item("103", "Jhol Momo", "Momo", 320, kitchen, false);
        Item("104", "C Momo", "Momo", 340, kitchen, false);
        var thakali = Item("201", "Thakali Set", "Thakali", 650, kitchen, false);
        Item("202", "Veg Thakali", "Thakali", 520, kitchen, true);
        var paneerTikka = Item("303", "Paneer Tikka", "Starters", 480, tandoor, true);
        Item("301", "Chicken Sekuwa", "Starters", 450, tandoor, false);
        var selRoti = Item("401", "Sel Roti", "Desserts", 120, kitchen, true);
        selRoti.IsAvailable = false;
        var tea1 = Item("501", "Masala Tea", "Drinks", 90, bar, true);
        Item("502", "Lemon Soda", "Drinks", 140, bar, true);
        var cokeItem = Item("503", "Coke", "Drinks", 120, bar, true, sc: false);
        Item("504", "Mineral Water", "Drinks", 60, bar, true, sc: false, taxed: false);
        Item("601", "Juju Dhau", "Desserts", 180, kitchen, true);
        Item("701", "Local Raksi", "Bar", 250, bar, true);
        await db.SaveChangesAsync(ct);

        db.Recipes.AddRange(
            new Recipe { MenuItemId = chickenMomo.MenuItemId, InventoryItemId = chicken.InventoryItemId, QuantityPerServing = 0.150m },
            new Recipe { MenuItemId = chickenMomo.MenuItemId, InventoryItemId = flour.InventoryItemId, QuantityPerServing = 0.100m },
            new Recipe { MenuItemId = vegMomo.MenuItemId, InventoryItemId = flour.InventoryItemId, QuantityPerServing = 0.100m },
            new Recipe { MenuItemId = jholMomo.MenuItemId, InventoryItemId = buff.InventoryItemId, QuantityPerServing = 0.150m },
            new Recipe { MenuItemId = jholMomo.MenuItemId, InventoryItemId = flour.InventoryItemId, QuantityPerServing = 0.100m },
            new Recipe { MenuItemId = thakali.MenuItemId, InventoryItemId = rice.InventoryItemId, QuantityPerServing = 0.200m },
            new Recipe { MenuItemId = thakali.MenuItemId, InventoryItemId = chicken.InventoryItemId, QuantityPerServing = 0.120m },
            new Recipe { MenuItemId = paneerTikka.MenuItemId, InventoryItemId = paneer.InventoryItemId, QuantityPerServing = 0.150m },
            new Recipe { MenuItemId = tea1.MenuItemId, InventoryItemId = tea.InventoryItemId, QuantityPerServing = 0.005m },
            new Recipe { MenuItemId = tea1.MenuItemId, InventoryItemId = milk.InventoryItemId, QuantityPerServing = 0.100m },
            new Recipe { MenuItemId = cokeItem.MenuItemId, InventoryItemId = coke.InventoryItemId, QuantityPerServing = 1m });

        var roles = await db.Roles.ToDictionaryAsync(r => r.Name, ct);
        var people = new (string User, string Name, string Role, string Designation, string Pin)[]
        {
            ("sita.manager", "Sita Shrestha", "Manager", "Manager", "4821"),
            ("hari.cashier", "Hari Thapa", "Cashier", "Cashier", "1111"),
            ("ram.waiter", "Ram Karki", "Waiter", "Waiter", "2222"),
            ("gita.waiter", "Gita Rai", "Waiter", "Waiter", "3333"),
            ("kitchen", "Kitchen display", "Kitchen", "Chef", "4444"),
            ("store", "Bikash Store", "Storekeeper", "Storekeeper", "5555"),
        };
        foreach (var p in people)
        {
            var staff = new Staff { OutletId = outlet.OutletId, FullName = p.Name, Designation = p.Designation, JoinDate = new DateOnly(2025, 1, 1), IsActive = true };
            db.Staff.Add(staff);
            await db.SaveChangesAsync(ct);
            var user = new User { OutletId = outlet.OutletId, Username = p.User, RoleId = roles[p.Role].RoleId, StaffId = staff.StaffId, IsActive = true };
            user.PasswordHash = passwords.Hash(user, demoPassword);
            user.PinHash = passwords.Hash(user, p.Pin);
            db.Users.Add(user);
        }
        var admin = await db.Users.FirstAsync(u => u.Username == "admin", ct);
        admin.PinHash ??= passwords.Hash(admin, "9999");

        db.Suppliers.Add(new Supplier { Name = "Himalayan Traders", ContactPerson = "Suman", Phone = "9800000000", PanVatNo = "301234567", IsActive = true });
        db.Discounts.AddRange(
            new Discount { Name = "Staff 10%", DiscountType = DiscountType.Percentage, Value = 10, ValidFrom = new DateTime(2025, 1, 1), IsActive = true },
            new Discount { Name = "Happy hour 20%", Code = "HAPPY20", OutletId = outlet.OutletId, DiscountType = DiscountType.Percentage, Value = 20, MaxDiscountAmount = 1000, ValidFrom = new DateTime(2025, 1, 1), RequiresApproval = true, IsActive = true },
            new Discount { Name = "Rs 100 off", Code = "FLAT100", DiscountType = DiscountType.FlatAmount, Value = 100, MinBillAmount = 1000, ValidFrom = new DateTime(2025, 1, 1), IsActive = true });
        db.Customers.Add(new Customer { FullName = "Anil Sharma", Phone = "9841000001", PanNo = "123456789", LoyaltyPoints = 0 });
        await db.SaveChangesAsync(ct);
        log.LogInformation("Demo data seeded.");
    }
}
