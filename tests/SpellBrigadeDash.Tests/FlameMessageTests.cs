using SpellBrigadeDash.Core;
using Xunit;

public class FlameMessageTests
{
    [Fact]
    public void RoundTrips()
    {
        var back = FlameMessage.Decode(new FlameMessage(12.5f, -3.25f, 1.2f, 1.5f, 42f).Encode());
        Assert.NotNull(back);
        Assert.Equal(new FlameMessage(12.5f, -3.25f, 1.2f, 1.5f, 42f), back!.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("D0;1;2;3;4;5")]
    [InlineData("D1;1;2;3;4")]
    [InlineData("D1;a;2;3;4;5")]
    [InlineData("D1;NaN;2;3;4;5")]
    public void BadMessagesAreRefused(string? text) => Assert.Null(FlameMessage.Decode(text));

    [Fact]
    public void ValuesAreClamped()
    {
        var back = FlameMessage.Decode("D1;0;0;999;999;99999999");
        Assert.NotNull(back);
        Assert.Equal(FlameMessage.MaxRadius, back!.Value.Radius);
        Assert.Equal(FlameMessage.MaxLife, back.Value.Life);
        Assert.Equal(FlameMessage.MaxPerTick, back.Value.PerTick);
    }
}
