using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Orders;

public sealed record OrderItemDto(int OrderItemId, int MenuItemId, string Code, string Name, string KitchenStationCode, decimal Quantity,
    decimal UnitPrice, decimal LineTotal, string? SpecialInstructions, OrderItemStatus Status, int? KotId, string? KotNo, string? VoidReason,
    bool IsServiceChargeable, int? TaxId, decimal BilledQuantity);
public sealed record OrderKotDto(int KotId, string KotNo, string StationCode, KotStatus Status, bool IsCancellation, DateTime CreatedAt);
public sealed record OrderBillDto(int BillId, string InvoiceNo, decimal GrandTotal, decimal PaidAmount, BillStatus Status);
public sealed record OrderDto(int OrderId, string OrderNo, DateOnly BusinessDate, OrderType OrderType, int? TableId, string? TableNo,
    int? CustomerId, string? CustomerName, int? WaiterId, string? WaiterName, byte GuestCount, OrderStatus Status, DateTime OrderedAt,
    string? Notes, DateTime? BillRequestedAt, int? ReservationId, decimal DepositAvailable, IReadOnlyList<OrderItemDto> Items,
    IReadOnlyList<OrderKotDto> Kots, IReadOnlyList<OrderBillDto> Bills, string RowVersion);
public sealed record OrderSummaryDto(int OrderId, string OrderNo, OrderType OrderType, string? TableNo, string? WaiterName,
    string? CustomerName, byte GuestCount, OrderStatus Status, DateTime OrderedAt, DateTime? BillRequestedAt, int ItemCount,
    decimal SubTotal, decimal EstimatedTotal, int PendingItems);

public sealed record OpenOrderRequest(OrderType OrderType, int? TableId, byte GuestCount, int? CustomerId, int? ReservationId,
    string? Notes, Guid? ClientId);
public sealed record AddItemLine(int MenuItemId, decimal Quantity, string? SpecialInstructions, Guid? ClientLineId);
public sealed record AddItemsRequest(IReadOnlyList<AddItemLine> Items, string? RowVersion);
public sealed record VoidItemRequest(string? Reason);
public sealed record TransferOrderRequest(int TableId);
public sealed record MergeOrderRequest(int SourceOrderId);
public sealed record CancelOrderRequest(string Reason);
public sealed record UpdateOrderRequest(byte GuestCount, int? CustomerId, string? Notes, string? RowVersion);

public sealed class OpenOrderRequestValidator : AbstractValidator<OpenOrderRequest>
{
    public OpenOrderRequestValidator()
    {
        RuleFor(x => x.OrderType).IsInEnum();
        RuleFor(x => x.TableId).NotNull().When(x => x.OrderType == OrderType.DineIn).WithMessage("Choose a table for a dine-in order.");
        RuleFor(x => x.TableId).Null().When(x => x.OrderType != OrderType.DineIn).WithMessage("Only dine-in orders have a table.");
        RuleFor(x => x.GuestCount).InclusiveBetween((byte)1, (byte)100).When(x => x.OrderType == OrderType.DineIn);
        RuleFor(x => x.Notes).MaximumLength(300);
    }
}

public sealed class AddItemsRequestValidator : AbstractValidator<AddItemsRequest>
{
    public AddItemsRequestValidator()
    {
        RuleFor(x => x.Items).NotEmpty().WithMessage("Add at least one item.");
        RuleFor(x => x.Items.Count).LessThanOrEqualTo(100);
        RuleForEach(x => x.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.MenuItemId).GreaterThan(0);
            i.RuleFor(x => x.Quantity).GreaterThan(0).LessThanOrEqualTo(999).PrecisionScale(9, 2, true);
            i.RuleFor(x => x.SpecialInstructions).MaximumLength(200);
        });
    }
}

public sealed class TransferOrderRequestValidator : AbstractValidator<TransferOrderRequest>
{
    public TransferOrderRequestValidator() => RuleFor(x => x.TableId).GreaterThan(0);
}

public sealed class MergeOrderRequestValidator : AbstractValidator<MergeOrderRequest>
{
    public MergeOrderRequestValidator() => RuleFor(x => x.SourceOrderId).GreaterThan(0);
}

public sealed class CancelOrderRequestValidator : AbstractValidator<CancelOrderRequest>
{
    public CancelOrderRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
}

public sealed class VoidItemRequestValidator : AbstractValidator<VoidItemRequest>
{
    public VoidItemRequestValidator() => RuleFor(x => x.Reason).MaximumLength(200);
}

public sealed class UpdateOrderRequestValidator : AbstractValidator<UpdateOrderRequest>
{
    public UpdateOrderRequestValidator()
    {
        RuleFor(x => x.GuestCount).InclusiveBetween((byte)0, (byte)100);
        RuleFor(x => x.Notes).MaximumLength(300);
    }
}
