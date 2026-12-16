using Rbs.Application.Features.Customers;
using Rbs.Application.Features.Outlets;
using Rbs.Domain.Enums;

namespace Rbs.Tests.Unit;

/// <summary>Loyalty arithmetic and the validators of the membership and points-offer requests.</summary>
public class LoyaltyRulesTests
{
    [Theory]
    [InlineData(999.99, 0.1, 0)]   // Rs 1000 = 1 point: under Rs 1000 earns nothing
    [InlineData(1000, 0.1, 1)]
    [InlineData(1999.99, 0.1, 1)]  // partial points are dropped, never rounded up
    [InlineData(2500, 0.1, 2)]
    [InlineData(250, 1, 2)]        // 1 point per Rs 100
    [InlineData(1000, 0, 0)]       // rate 0 switches earning off
    [InlineData(0, 1, 0)]
    [InlineData(-500, 1, 0)]       // a negative amount never takes points away
    public void Points_earned_follow_the_configured_rate(decimal amount, decimal per100, int expected) =>
        LoyaltyRules.PointsEarned(amount, per100).Should().Be(expected);

    [Theory]
    [InlineData(20, 1, 20)]
    [InlineData(3, 0.335, 1.01)]   // money rounds half away from zero to paisa
    [InlineData(0, 5, 0)]
    [InlineData(10, 0, 0)]
    [InlineData(-10, 1, 0)]
    public void Redemption_value_uses_the_point_value(int points, decimal pointValue, decimal expected) =>
        LoyaltyRules.RedemptionValue(points, pointValue).Should().Be(expected);

    [Fact]
    public void A_bill_deducts_redeemed_points_plus_the_offer_cost()
    {
        LoyaltyRules.PointsToDeduct(20, 50).Should().Be(70);
        LoyaltyRules.PointsToDeduct(0, 0).Should().Be(0);
        LoyaltyRules.PointsToDeduct(-5, 10).Should().Be(10, "negative inputs never add points back");
    }

    [Fact]
    public void An_adjustment_needs_non_zero_points_and_a_reason()
    {
        var v = new LoyaltyAdjustmentRequestValidator();
        v.Validate(new LoyaltyAdjustmentRequest(25, "Welcome bonus")).IsValid.Should().BeTrue();
        v.Validate(new LoyaltyAdjustmentRequest(-25, "Correction")).IsValid.Should().BeTrue();
        v.Validate(new LoyaltyAdjustmentRequest(0, "Nothing")).IsValid.Should().BeFalse();
        v.Validate(new LoyaltyAdjustmentRequest(10, " ")).IsValid.Should().BeFalse();
        v.Validate(new LoyaltyAdjustmentRequest(10, new string('x', 201))).IsValid.Should().BeFalse();
        v.Validate(new LoyaltyAdjustmentRequest(2_000_000, "Too many")).IsValid.Should().BeFalse();
    }

    private static SaveDiscountRequest Offer(int pointsCost, DiscountAppliesTo appliesTo = DiscountAppliesTo.Bill) =>
        new("Members 10%", null, DiscountType.Percentage, 10, 0, null, DateTime.UtcNow, null, false, true, false, appliesTo,
            appliesTo == DiscountAppliesTo.Items ? [1] : null, null, pointsCost);

    [Fact]
    public void A_points_offer_must_cover_the_whole_bill()
    {
        var v = new SaveDiscountRequestValidator();
        v.Validate(Offer(50)).IsValid.Should().BeTrue();
        v.Validate(Offer(0, DiscountAppliesTo.Items)).IsValid.Should().BeTrue("an ordinary item discount is still allowed");
        v.Validate(Offer(50, DiscountAppliesTo.Items)).IsValid.Should().BeFalse();
        v.Validate(Offer(-1)).IsValid.Should().BeFalse();
    }
}
