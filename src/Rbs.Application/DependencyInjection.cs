using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Rbs.Application.Common;
using Rbs.Application.Features.Access;
using Rbs.Application.Features.AuditLogs;
using Rbs.Application.Features.Auth;
using Rbs.Application.Features.Bills;
using Rbs.Application.Features.Customers;
using Rbs.Application.Features.Inventory;
using Rbs.Application.Features.Kitchen;
using Rbs.Application.Features.Menu;
using Rbs.Application.Features.Orders;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Purchasing;
using Rbs.Application.Features.Reports;
using Rbs.Application.Features.Settings;
using Rbs.Application.Features.Shifts;
using Rbs.Application.Features.Tables;
using Rbs.Application.Features.Users;

namespace Rbs.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);
        services.AddScoped<PermissionService>();
        services.AddScoped<AuthService>();
        services.AddScoped<UserService>();
        services.AddScoped<OutletService>();
        services.AddScoped<LayoutSettingsService>();
        services.AddScoped<OutletImageService>();
        services.AddScoped<TableService>();
        services.AddScoped<ReservationService>();
        services.AddScoped<CustomerService>();
        services.AddScoped<ShiftService>();
        services.AddScoped<MenuService>();
        services.AddScoped<OrderService>();
        services.AddScoped<KitchenService>();
        services.AddScoped<BillingService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<InventoryService>();
        services.AddScoped<PurchasingService>();
        services.AddScoped<ReportService>();
        services.AddScoped<AuditLogService>();
        services.AddScoped<Features.ErrorLogs.ErrorLogService>();

        services.AddScoped<SystemSettingService>();
        services.AddScoped<MenuAccessService>();

        // generic CRUD (Common/Crud/CrudService) for simple master data
        services.AddScoped<NavMenuService>();
        services.AddScoped<KitchenStationService>();
        services.AddScoped<PrinterService>();
        services.AddScoped<TaxService>();
        services.AddScoped<SupplierService>();
        return services;
    }
}
