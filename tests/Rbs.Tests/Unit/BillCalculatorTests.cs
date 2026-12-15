using Rbs.Application.Billing;

namespace Rbs.Tests.Unit;

public class BillCalculatorTests
{
    private static readonly BillRates Rates = new(10, 13);
    private static BillLine Vatable(decimal amount, decimal itemDiscount = 0, bool sc = true) => new(amount, itemDiscount, sc, 1);

    [Fact]
    public void Worked_example_from_the_design_document()
    {
        // Subtotal 2,000, discount 200, SC 10% = 180, VAT 13% on 1,980 = 257.40, round-off -0.40, total 2,237.
        var t = BillCalculator.Calculate([Vatable(1200), Vatable(800)], 200, Rates);

        t.SubTotal.Should().Be(2000);
        t.DiscountAmount.Should().Be(200);
        t.Net.Should().Be(1800);
        t.ServiceCharge.Should().Be(180);
        t.TaxableAmount.Should().Be(1980);
        t.VatAmount.Should().Be(257.40m);
        t.RoundOff.Should().Be(-0.40m);
        t.GrandTotal.Should().Be(2237);
        t.Taxes.Should().ContainSingle().Which.Should().Be(new TaxShare(1, 1980, 257.40m));
    }

    [Fact]
    public void Bill_discount_is_spread_pro_rata_before_service_charge_gap_I4()
    {
        // 1,500 chargeable + 500 not chargeable, 200 off the bill: chargeable keeps 90% = 1,350, SC = 135.
        var t = BillCalculator.Calculate([Vatable(1500), Vatable(500, sc: false)], 200, Rates);

        t.ServiceCharge.Should().Be(135);
        t.TaxableAmount.Should().Be(1935);
        t.VatAmount.Should().Be(251.55m);
        t.RoundOff.Should().Be(0.45m);
        t.GrandTotal.Should().Be(2187); // 1,800 + 135 + 251.55 = 2,186.55
    }

    [Fact]
    public void Item_discount_reduces_only_its_line()
    {
        var t = BillCalculator.Calculate([Vatable(1000, itemDiscount: 100), Vatable(500)], 0, Rates);

        t.ItemDiscount.Should().Be(100);
        t.BillDiscount.Should().Be(0);
        t.Net.Should().Be(1400);
        t.ServiceCharge.Should().Be(140);
        t.VatAmount.Should().Be(200.20m);
        t.GrandTotal.Should().Be(1740);
    }

    [Fact]
    public void Exempt_lines_get_service_charge_but_no_vat_on_their_value()
    {
        var t = BillCalculator.Calculate([Vatable(1000), new BillLine(100, 0, true, null)], 0, Rates);

        t.ExemptAmount.Should().Be(100);
        t.ServiceCharge.Should().Be(110);
        t.TaxableAmount.Should().Be(1110); // VAT-able net + all service charge
        t.VatAmount.Should().Be(144.30m);
        t.GrandTotal.Should().Be(1354); // 1100 + 110 + 144.30 = 1354.30
        t.RoundOff.Should().Be(-0.30m);
    }

    [Fact]
    public void Discount_larger_than_the_bill_is_capped()
    {
        var t = BillCalculator.Calculate([Vatable(300)], 1000, Rates);

        t.BillDiscount.Should().Be(300);
        t.Net.Should().Be(0);
        t.GrandTotal.Should().Be(0);
        t.Taxes.Should().BeEmpty();
    }

    [Fact]
    public void Item_discount_larger_than_its_line_is_capped()
    {
        var t = BillCalculator.Calculate([Vatable(100, itemDiscount: 150)], 0, Rates);
        t.ItemDiscount.Should().Be(100);
        t.Net.Should().Be(0);
    }

    [Theory]
    [InlineData(100.50, 0, 101)] // half rounds away from zero
    [InlineData(100.49, 0, 100)]
    public void Grand_total_rounds_to_the_nearest_rupee(decimal amount, decimal sc, decimal expected)
    {
        var t = BillCalculator.Calculate([new BillLine(amount, 0, false, null)], 0, new BillRates(sc, 0));
        t.GrandTotal.Should().Be(expected);
        (t.Net + t.ServiceCharge + t.VatAmount + t.RoundOff).Should().Be(t.GrandTotal);
    }

    [Fact]
    public void Taxes_are_split_by_tax_and_sum_to_the_totals()
    {
        var lines = new[] { new BillLine(333, 0, true, 1), new BillLine(333, 0, true, 2), new BillLine(334, 0, true, 2) };
        var t = BillCalculator.Calculate(lines, 10, Rates);

        t.Taxes.Should().HaveCount(2);
        t.Taxes.Sum(x => x.TaxableAmount).Should().Be(t.TaxableAmount);
        t.Taxes.Sum(x => x.TaxAmount).Should().Be(t.VatAmount);
    }

    [Fact]
    public void Empty_bill_is_all_zero()
    {
        var t = BillCalculator.Calculate([], 0, Rates);
        t.GrandTotal.Should().Be(0);
        t.Taxes.Should().BeEmpty();
    }

    [Fact]
    public void Negative_inputs_are_rejected()
    {
        FluentActions.Invoking(() => BillCalculator.Calculate([Vatable(-1)], 0, Rates)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => BillCalculator.Calculate([Vatable(1)], 0, new BillRates(-1, 13))).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(true, 10, 1000, null, 100)]
    [InlineData(true, 20, 1000, 150.0, 150)]
    [InlineData(false, 300, 1000, null, 300)]
    [InlineData(false, 3000, 1000, null, 1000)]
    public void Discount_value_applies_percentage_cap_and_base(bool pct, decimal value, decimal baseAmount, double? cap, decimal expected) =>
        BillCalculator.DiscountValue(pct, value, baseAmount, (decimal?)cap).Should().Be(expected);

    [Fact]
    public void Change_due_and_short_tender()
    {
        BillCalculator.Change(2500, 2237).Should().Be(263);
        FluentActions.Invoking(() => BillCalculator.Change(100, 2237)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Inclusive_prices_are_converted_to_pre_vat_amounts() =>
        BillCalculator.ExcludeVat(113, 13).Should().Be(100);

    [Fact]
    public void Only_service_charge_is_taxed_when_every_line_is_exempt()
    {
        var t = BillCalculator.Calculate([new BillLine(1000, 0, true, null)], 0, Rates);

        t.ServiceCharge.Should().Be(100);
        t.TaxableAmount.Should().Be(100);
        t.VatAmount.Should().Be(13);
        t.Taxes.Should().ContainSingle().Which.Should().Be(new TaxShare(null, 100, 13));
    }

    [Fact]
    public void Service_charge_tax_goes_untagged_when_the_vatable_lines_are_fully_discounted()
    {
        var t = BillCalculator.Calculate([Vatable(200, itemDiscount: 200), new BillLine(1000, 0, true, null)], 0, Rates);

        t.TaxableAmount.Should().Be(100);
        t.Taxes.Should().ContainSingle().Which.TaxId.Should().BeNull();
    }

    [Fact]
    public void Negative_discount_values_are_rejected() =>
        FluentActions.Invoking(() => BillCalculator.DiscountValue(true, -1, 100)).Should().Throw<ArgumentOutOfRangeException>();
}
