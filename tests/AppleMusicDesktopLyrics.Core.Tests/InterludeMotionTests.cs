using AppleMusicDesktopLyrics.Core.Services;

namespace AppleMusicDesktopLyrics.Core.Tests;

/// <summary>The three dots shown while nobody sings.</summary>
public sealed class InterludeMotionTests
{
    private static readonly TimeSpan Start = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan End = TimeSpan.FromSeconds(26);

    private static InterludeState At(double seconds) =>
        InterludeMotion.Evaluate(Start, End, TimeSpan.FromSeconds(seconds));

    [Fact]
    public void DotsTakeTheColourOneAfterAnother()
    {
        // The colours take 15 of the 16 s, 5 s for each dot.
        Assert.Equal((0d, 0d, 0d), Lit(10));
        Assert.Equal((0.5, 0d, 0d), Lit(12.5));
        Assert.Equal((1d, 0.5, 0d), Lit(17.5));
        Assert.Equal((1d, 1d, 0.5), Lit(22.5));
        Assert.Equal((1d, 1d, 1d), Lit(25));

        static (double, double, double) Lit(double seconds)
        {
            var state = At(seconds);
            return (Math.Round(state.First, 6), Math.Round(state.Second, 6), Math.Round(state.Third, 6));
        }
    }

    [Fact]
    public void DotsBreatheSlowlyAroundTheirSize()
    {
        Assert.Equal(1, At(10).Scale, 6);
        Assert.Equal(1.12, At(11).Scale, 6);
        Assert.Equal(1, At(12).Scale, 6);
        Assert.Equal(0.88, At(13).Scale, 6);
        Assert.Equal(1.12, At(15).Scale, 6);

        // No jump anywhere, also not where the closing movement takes over.
        var steps = Enumerable.Range(0, 480).Select(step => At(10 + step / 30d).Scale).ToArray();
        Assert.All(steps.Zip(steps.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, -0.08, 0.05));
    }

    [Fact]
    public void DotsSwellAndVanishBeforeTheNextLine()
    {
        Assert.Equal(1, At(25).Opacity, 6);
        Assert.True(At(25.4).Scale > 1.2);
        Assert.True(At(25.9).Opacity < 0.2);
        Assert.Equal(0, At(26).Opacity, 6);
        // Positions outside the interlude stay within its ends.
        Assert.Equal(At(10), At(3));
        Assert.Equal(At(26), At(40));
    }
}
