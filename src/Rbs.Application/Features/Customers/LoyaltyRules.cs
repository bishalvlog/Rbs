using Rbs.Domain.Common;

namespace Rbs.Application.Features.Customers;

/// <summary>
/// Loyalty arithmetic. The rates come from the outlet's settings (LoyaltyPointsPer100, LoyaltyPointValue), never from code,
/// and are read when a bill is paid or a discount applied: points already posted are never recalculated, so changing a
/// rate only affects bills paid from then on.
/// </summary>
public static class LoyaltyRules
{
    /// <summary>Whole points earned on a paid amount; partial points are dropped. Example: 0.1 per Rs 100 = 1 point per Rs 1000.</summary>
    public static int PointsEarned(decimal paidAmount, decimal pointsPer100) =>
        paidAmount <= 0 || pointsPer100 <= 0 ? 0 : (int)Math.Floor(paidAmount / 100m * pointsPer100);

    /// <summary>Money off for redeemed points at the outlet's point value.</summary>
    public static decimal RedemptionValue(int points, decimal pointValue) => points <= 0 || pointValue <= 0 ? 0 : Money.Round2(points * pointValue);

    /// <summary>Total points a bill takes from the member when it is paid.</summary>
    public static int PointsToDeduct(int redeemed, int offerCost) => Math.Max(0, redeemed) + Math.Max(0, offerCost);
}
