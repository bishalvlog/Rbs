using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Tests.Unit;

public class InventoryItemTests
{
    [Fact]
    public void Receiving_goods_updates_the_weighted_average_cost()
    {
        var item = new InventoryItem { Name = "Chicken", Unit = "kg", CurrentStock = 10, AverageCost = 500, ReorderLevel = 5 };
        item.Receive(10, 600);
        item.CurrentStock.Should().Be(20);
        item.AverageCost.Should().Be(550);
    }

    [Fact]
    public void Negative_stock_does_not_distort_the_average()
    {
        var item = new InventoryItem { Name = "Flour", Unit = "kg", CurrentStock = -2, AverageCost = 80 };
        item.Receive(10, 100);
        item.CurrentStock.Should().Be(8);
        item.AverageCost.Should().Be(100);
    }

    [Fact]
    public void Low_stock_at_or_below_reorder_level()
    {
        new InventoryItem { Name = "x", Unit = "kg", CurrentStock = 5, ReorderLevel = 5 }.IsLow.Should().BeTrue();
        new InventoryItem { Name = "x", Unit = "kg", CurrentStock = 6, ReorderLevel = 5 }.IsLow.Should().BeFalse();
    }

    [Fact]
    public void Receiving_zero_is_rejected() =>
        FluentActions.Invoking(() => new InventoryItem { Name = "x", Unit = "kg" }.Receive(0, 1)).Should().Throw<DomainException>();
}
