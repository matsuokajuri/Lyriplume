using Windows.UI.Composition;

namespace Lyriplume.App.Composition;

/// <summary>How a value changes with time, as few points with straight lines between
/// them.</summary>
internal sealed class Track
{
    private readonly double _tolerance;
    private readonly List<(double Time, double Value)> _points = [];
    // Of the lines from the last point that pass all values since then close enough.
    private double _lowest;
    private double _highest;
    private (double Time, double Value) _last;

    /// <param name="tolerance">How far a value may be from its line.</param>
    public Track(double tolerance) => _tolerance = tolerance;

    public IReadOnlyList<(double Time, double Value)> Points
    {
        get
        {
            Finish();
            return _points;
        }
    }

    public bool IsConstant => Points.Count < 2;

    /// <param name="time">In seconds, later than those before.</param>
    public void Add(double time, double value)
    {
        if (_points.Count == 0)
        {
            _points.Add((time, value));
            Start((time, value));
            return;
        }

        var from = _points[^1];
        var span = time - from.Time;
        if (span <= 0)
        {
            return;
        }

        var slope = (value - from.Value) / span;
        if (slope < _lowest || slope > _highest)
        {
            _points.Add(_last);
            Start(_last);
            Add(time, value);
            return;
        }

        _lowest = Math.Max(_lowest, (value - _tolerance - from.Value) / span);
        _highest = Math.Min(_highest, (value + _tolerance - from.Value) / span);
        _last = (time, value);
    }

    /// <summary>An animation from the time 0 on, or null if the value stays the same.</summary>
    public ScalarKeyFrameAnimation? CreateAnimation(Compositor compositor, CompositionEasingFunction linear)
    {
        var points = Points;
        if (points.Count < 2 || points[^1].Time <= 0)
        {
            return null;
        }

        var duration = points[^1].Time;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = TimeSpan.FromSeconds(duration);
        animation.InsertKeyFrame(0, (float)points[0].Value);
        foreach (var (time, value) in points)
        {
            animation.InsertKeyFrame((float)Math.Clamp(time / duration, 0, 1), (float)value, linear);
        }

        return animation;
    }

    private void Start((double Time, double Value) point) =>
        (_lowest, _highest, _last) = (double.NegativeInfinity, double.PositiveInfinity, point);

    private void Finish()
    {
        if (_points.Count == 0 || _last.Time <= _points[^1].Time)
        {
            return;
        }

        if (_points.Count > 1 || Math.Abs(_last.Value - _points[^1].Value) > 1e-9 || _lowest > 0 || _highest < 0)
        {
            _points.Add(_last);
            Start(_last);
        }
    }
}
