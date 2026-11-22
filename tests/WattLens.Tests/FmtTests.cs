using Xunit;

namespace WattLens.Tests;

public class FmtTests
{
    [Theory]
    [InlineData(0, "0.0")]
    [InlineData(4.26, "4.3")]
    [InlineData(-4.26, "4.3")]
    [InlineData(9.94, "9.9")]
    [InlineData(10, "10")]
    [InlineData(-12.6, "13")]
    public void W_uses_one_decimal_below_ten_and_ignores_sign(double watts, string expected) =>
        Assert.Equal(expected, Fmt.W(watts));

    [Theory]
    [InlineData(0, "<1m")]
    [InlineData(59, "<1m")]
    [InlineData(60, "1m")]
    [InlineData(3599, "59m")]
    [InlineData(3600, "1h 00m")]
    [InlineData(5400, "1h 30m")]
    [InlineData(356400, "99h 00m")]
    [InlineData(356460, "99h+")]
    public void Dur_formats_each_range(int seconds, string expected) =>
        Assert.Equal(expected, Fmt.Dur(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Hours_shows_placeholder_for_unusable_values(double hours) =>
        Assert.Equal("--", Fmt.Hours(hours));

    [Fact]
    public void Hours_formats_positive_values() => Assert.Equal("2h 30m", Fmt.Hours(2.5));
}
