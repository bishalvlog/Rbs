using Rbs.Domain.Common;

namespace Rbs.Tests.Unit;

public class MoneyTests
{
    [Fact]
    public void Split_three_ways_gives_leftover_paisa_to_the_last_part_gap_I6()
    {
        var parts = Money.SplitEqually(100, 3);
        parts.Should().Equal(33.33m, 33.33m, 33.34m);
        parts.Sum().Should().Be(100);
    }

    [Fact]
    public void Split_rejects_zero_ways() =>
        FluentActions.Invoking(() => Money.SplitEqually(100, 0)).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void Allocate_is_proportional_and_exact()
    {
        var parts = Money.Allocate(100, [1, 1, 1]);
        parts.Should().Equal(33.33m, 33.33m, 33.34m);
        Money.Allocate(10, [3, 1]).Should().Equal(7.5m, 2.5m);
        Money.Allocate(10, [0, 0]).Should().Equal(0m, 10m);
        Money.Allocate(10, []).Should().BeEmpty();
    }

    [Theory]
    [InlineData(2.345, 2.35)]
    [InlineData(-2.345, -2.35)]
    [InlineData(2.344, 2.34)]
    public void Round2_is_half_away_from_zero(decimal input, decimal expected) => Money.Round2(input).Should().Be(expected);
}
