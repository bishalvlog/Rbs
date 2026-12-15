using Rbs.Domain.Common;

namespace Rbs.Application.Billing;

/// <summary>One bill line as the calculator sees it.</summary>
/// <param name="Amount">Quantity × unit price (pre-VAT).</param>
/// <param name="ItemDiscount">Item-level discount on this line (gap I5).</param>
/// <param name="ServiceChargeable">False for items flagged not service-chargeable.</param>
/// <param name="TaxId">Tax of the menu item; null = VAT exempt.</param>
public sealed record BillLine(decimal Amount, decimal ItemDiscount, bool ServiceChargeable, int? TaxId)
{
    public bool Vatable => TaxId.HasValue;
}

public sealed record BillRates(decimal ServiceChargePct, decimal VatPct);

public sealed record TaxShare(int? TaxId, decimal TaxableAmount, decimal TaxAmount);

public sealed record BillTotals(
    decimal SubTotal,
    decimal ItemDiscount,
    decimal BillDiscount,
    decimal DiscountAmount,
    decimal Net,
    decimal ServiceCharge,
    decimal TaxableAmount,
    decimal ExemptAmount,
    decimal VatAmount,
    decimal RoundOff,
    decimal GrandTotal,
    IReadOnlyList<TaxShare> Taxes);

/// <summary>
/// The billing engine (FR-BIL-01). Pure and database-free so it can be unit tested to 100%.
/// Order of operations: item discounts, then the bill discount spread pro rata over the lines (gap I4),
/// then service charge on the chargeable part, then VAT on the VAT-able part plus the service charge,
/// then the grand total rounded to the nearest rupee, half away from zero (NFR-INT-03).
/// The React preview (src/shared/lib/billCalc.ts) implements the same steps.
/// </summary>
public static class BillCalculator
{
    public static BillTotals Calculate(IReadOnlyList<BillLine> lines, decimal billDiscount, BillRates rates)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (rates.ServiceChargePct < 0 || rates.VatPct < 0) throw new ArgumentOutOfRangeException(nameof(rates));
        if (lines.Any(l => l.Amount < 0)) throw new ArgumentException("Line amounts cannot be negative.", nameof(lines));

        var subTotal = lines.Sum(l => l.Amount);
        var lineNets = lines.Select(l => l.Amount - Math.Clamp(l.ItemDiscount, 0, l.Amount)).ToArray();
        var itemDiscount = subTotal - lineNets.Sum();
        var afterItems = subTotal - itemDiscount;

        var billDisc = Math.Clamp(Money.Round2(billDiscount), 0, afterItems);
        var keep = afterItems == 0 ? 0 : 1 - billDisc / afterItems; // share of each line left after the bill discount
        var discount = itemDiscount + billDisc;
        var net = subTotal - discount;

        decimal SumNet(Func<BillLine, bool> filter) =>
            lines.Select((l, i) => filter(l) ? lineNets[i] : 0).Sum();

        var serviceCharge = Money.Round2(SumNet(l => l.ServiceChargeable) * keep * rates.ServiceChargePct / 100);
        var vatableNet = Money.Round2(SumNet(l => l.Vatable) * keep);
        var taxable = vatableNet + serviceCharge;
        var exempt = net - vatableNet;
        var vat = Money.Round2(taxable * rates.VatPct / 100);
        var exact = net + serviceCharge + vat;
        var grandTotal = Money.Round0(exact);

        return new BillTotals(
            subTotal, itemDiscount, billDisc, discount, net, serviceCharge, taxable, exempt, vat,
            grandTotal - exact, grandTotal, SplitTaxes(lines, lineNets, taxable, vat));
    }

    /// <summary>Breaks the taxable amount and VAT down by tax (BillTaxes), weighted by each tax's VAT-able lines.</summary>
    private static List<TaxShare> SplitTaxes(IReadOnlyList<BillLine> lines, decimal[] lineNets, decimal taxable, decimal vat)
    {
        if (taxable == 0 && vat == 0) return [];
        var groups = lines
            .Select((l, i) => (l.TaxId, Net: lineNets[i]))
            .Where(x => x.TaxId.HasValue)
            .GroupBy(x => x.TaxId)
            .Select(g => (TaxId: g.Key, Weight: g.Sum(x => x.Net)))
            .OrderBy(g => g.TaxId)
            .ToList();
        if (groups.Count == 0 || groups.All(g => g.Weight == 0))
            return [new TaxShare(null, taxable, vat)]; // only service charge is taxed

        var weights = groups.Select(g => g.Weight).ToList();
        var taxableParts = Money.Allocate(taxable, weights);
        var vatParts = Money.Allocate(vat, weights);
        return groups.Select((g, i) => new TaxShare(g.TaxId, taxableParts[i], vatParts[i])).ToList();
    }

    /// <summary>Resolves a percentage or flat discount against a base, applying the scheme cap.</summary>
    public static decimal DiscountValue(bool isPercentage, decimal value, decimal baseAmount, decimal? cap = null)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        var amount = isPercentage ? Money.Round2(baseAmount * value / 100) : value;
        if (cap.HasValue) amount = Math.Min(amount, cap.Value);
        return Math.Clamp(amount, 0, baseAmount);
    }

    /// <summary>Change due for a cash payment (FR-PAY-03).</summary>
    public static decimal Change(decimal tendered, decimal amount)
    {
        if (tendered < amount) throw new ArgumentException("Tendered amount is less than the amount paid.", nameof(tendered));
        return tendered - amount;
    }

    /// <summary>Converts a VAT-inclusive price to its pre-VAT amount (Taxes.IsInclusive).</summary>
    public static decimal ExcludeVat(decimal inclusivePrice, decimal vatPct) =>
        Money.Round2(inclusivePrice * 100 / (100 + vatPct));
}
