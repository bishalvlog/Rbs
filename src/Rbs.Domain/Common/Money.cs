namespace Rbs.Domain.Common;

/// <summary>Money helpers: decimal only, rounding half away from zero (NFR-INT-03).</summary>
public static class Money
{
    public static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal Round0(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);

    public static decimal Round3(decimal value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Splits <paramref name="total"/> (2 dp) into parts proportional to <paramref name="weights"/>.
    /// Every part is rounded to 2 dp and the leftover paisa goes to the last part, so the parts always sum to the total.
    /// </summary>
    public static decimal[] Allocate(decimal total, IReadOnlyList<decimal> weights)
    {
        var result = new decimal[weights.Count];
        if (weights.Count == 0) return result;
        var weightSum = weights.Sum();
        decimal allocated = 0;
        for (var i = 0; i < weights.Count - 1; i++)
        {
            result[i] = weightSum == 0 ? 0 : Round2(total * weights[i] / weightSum);
            allocated += result[i];
        }
        result[^1] = total - allocated;
        return result;
    }

    /// <summary>Splits an amount into <paramref name="ways"/> equal parts; the last part takes the leftover paisa (gap I6).</summary>
    public static decimal[] SplitEqually(decimal total, int ways)
    {
        if (ways < 1) throw new ArgumentOutOfRangeException(nameof(ways));
        var part = Math.Truncate(total * 100 / ways) / 100;
        var result = Enumerable.Repeat(part, ways).ToArray();
        result[^1] = total - part * (ways - 1);
        return result;
    }
}
