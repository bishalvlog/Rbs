using Rbs.Domain.Services;

namespace Rbs.Tests.Unit;

public class NepaliCalendarTests
{
    [Theory]
    [InlineData(1943, 4, 14, 2000, 1, 1)]
    [InlineData(2026, 12, 10, 2083, 8, 24)]
    [InlineData(2026, 7, 17, 2083, 4, 1)]
    public void Converts_ad_to_bs(int y, int m, int d, int by, int bm, int bd) =>
        NepaliCalendar.ToBs(new DateOnly(y, m, d)).Should().Be(new BsDate(by, bm, bd));

    [Fact]
    public void Round_trips_every_day_of_a_year()
    {
        for (var day = new DateOnly(2025, 1, 1); day < new DateOnly(2027, 1, 1); day = day.AddDays(1))
            NepaliCalendar.ToAd(NepaliCalendar.ToBs(day)).Should().Be(day);
    }

    [Theory]
    [InlineData(2026, 7, 16, "2082/83")] // last day of Ashadh 2083
    [InlineData(2026, 7, 17, "2083/84")] // Shrawan 1 starts the fiscal year
    [InlineData(2026, 12, 10, "2083/84")]
    public void Fiscal_year_starts_on_shrawan_1(int y, int m, int d, string fy) =>
        NepaliCalendar.FiscalYear(new DateOnly(y, m, d)).Should().Be(fy);

    [Fact]
    public void Month_range_covers_the_whole_bs_month()
    {
        var (from, to) = NepaliCalendar.MonthRange(2083, 8);
        NepaliCalendar.ToBs(from).Should().Be(new BsDate(2083, 8, 1));
        NepaliCalendar.ToBs(to).Day.Should().Be(NepaliCalendar.DaysInMonth(2083, 8));
    }

    [Fact]
    public void Rejects_dates_outside_the_table()
    {
        FluentActions.Invoking(() => NepaliCalendar.ToBs(new DateOnly(1900, 1, 1))).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => NepaliCalendar.ToAd(new BsDate(2083, 13, 1))).Should().Throw<ArgumentOutOfRangeException>();
    }
}
