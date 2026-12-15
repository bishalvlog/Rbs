using Rbs.Application.Features.Bills;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Tests.Unit;

public class BillSplitTests
{
    private static OrderItem Item(int id, decimal qty, decimal price, bool inclusive = false) => new()
    {
        OrderItemId = id, Quantity = qty, UnitPrice = price, LineTotal = qty * price,
        MenuItem = new MenuItem { Name = $"Item {id}", TaxId = 1, IsServiceChargeable = true, Tax = new Tax { Name = "VAT", Rate = 13, IsInclusive = inclusive } },
    };

    [Fact]
    public void Single_bill_has_every_line()
    {
        var groups = BillingService.BuildGroups(new GenerateBillRequest(SplitMode.Single, null, null, null),
            [(Item(1, 2, 280), 2m), (Item(2, 1, 220), 1m)], 13);

        groups.Should().ContainSingle();
        groups[0].Sum(l => l.Amount).Should().Be(780);
    }

    [Fact]
    public void Equal_split_shares_each_line_and_keeps_the_total()
    {
        var groups = BillingService.BuildGroups(new GenerateBillRequest(SplitMode.Equal, 3, null, null), [(Item(1, 1, 1000), 1m)], 13);

        groups.Should().HaveCount(3);
        groups.Select(g => g.Single().Amount).Should().Equal(333.33m, 333.33m, 333.34m);
    }

    [Fact]
    public void Split_by_item_follows_the_requested_groups()
    {
        var a = Item(1, 2, 280);
        var b = Item(2, 1, 220);
        var r = new GenerateBillRequest(SplitMode.ByItem, null, [[new SplitLine(1, 1), new SplitLine(2, 1)], [new SplitLine(1, 1)]], null);

        var groups = BillingService.BuildGroups(r, [(a, 2m), (b, 1m)], 13);

        groups.Should().HaveCount(2);
        groups[0].Sum(l => l.Amount).Should().Be(500);
        groups[1].Sum(l => l.Amount).Should().Be(280);
    }

    [Fact]
    public void Split_by_item_must_place_every_unit()
    {
        var r = new GenerateBillRequest(SplitMode.ByItem, null, [[new SplitLine(1, 1)]], null);
        FluentActions.Invoking(() => BillingService.BuildGroups(r, [(Item(1, 2, 280), 2m)], 13)).Should().Throw<DomainException>();
    }

    [Fact]
    public void Inclusive_prices_are_billed_net_of_vat()
    {
        var groups = BillingService.BuildGroups(new GenerateBillRequest(SplitMode.Single, null, null, null), [(Item(1, 1, 113, inclusive: true), 1m)], 13);
        groups[0].Single().Amount.Should().Be(100);
    }
}
