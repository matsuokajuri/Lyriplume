namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>How the three dots of an interlude look at one moment.</summary>
/// <param name="Scale">Size of the group, 1 at rest.</param>
/// <param name="Opacity">Fades the group out just before the lyrics go on.</param>
/// <param name="First">How far the first dot has taken the highlight colour.</param>
public sealed record InterludeState(
    double Scale,
    double Opacity,
    double First,
    double Second,
    double Third);

/// <summary>
/// Motion of the three dots shown while nobody sings: they breathe slowly, take
/// the highlight colour one after another as the interlude goes by, and swell and
/// vanish right before the next line.
/// </summary>
public static class InterludeMotion
{
    /// <summary>
    /// Shorter breaks have no dots. Breaks between lines are either pauses within
    /// a verse (mostly under 5 s, thinning out towards 8 s) or real interludes
    /// (mostly 9 s and more), counted in 371 songs.
    /// </summary>
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromSeconds(8);

    private const double BreathSeconds = 4;
    private const double BreathAmount = 0.12;
    private const double ClosingSeconds = 1;
    private const double ClosingPeak = 1.25;
    private const double ClosingEnd = 0.4;

    public static InterludeState Evaluate(TimeSpan start, TimeSpan end, TimeSpan position)
    {
        var duration = Math.Max(0.001, (end - start).TotalSeconds);
        var elapsed = Math.Clamp((position - start).TotalSeconds, 0, duration);
        var closingSeconds = Math.Min(ClosingSeconds, duration / 4);
        // The last dot is done when the group starts to leave.
        var progress = Math.Min(1, elapsed / (duration - closingSeconds)) * 3;

        var breath = 1 + BreathAmount * Math.Sin(2 * Math.PI * elapsed / BreathSeconds);
        var closing = Math.Clamp(1 - (duration - elapsed) / closingSeconds, 0, 1);
        var closingScale = ClosingPeak
            + (ClosingEnd - ClosingPeak) * SmoothStep((closing - 0.4) / 0.6);
        var blend = SmoothStep(closing / 0.4);
        return new InterludeState(
            breath + (closingScale - breath) * blend,
            1 - SmoothStep((closing - 0.55) / 0.45),
            Math.Clamp(progress, 0, 1),
            Math.Clamp(progress - 1, 0, 1),
            Math.Clamp(progress - 2, 0, 1));
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
