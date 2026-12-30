namespace Lyriplume.Core.Services;

/// <summary>
/// The way of the overlay while it is dragged. The middle lines of the screen attract it
/// like magnets: close to one it glides there, and it stays until it is pulled well away.
/// </summary>
public sealed class OverlayDrag(double height, IReadOnlyList<OverlayScreen> screens, bool snaps, bool glides)
{
    private readonly Magnet _across = new();
    private readonly Magnet _down = new();
    private OverlayPlacement? _pointed;

    /// <summary>Where to show it now.</summary>
    /// <param name="center">Where the pointer has taken it, without the magnets.</param>
    /// <param name="elapsed">The time since the last call.</param>
    public OverlayPlacement Move(double center, double bottom, TimeSpan elapsed)
    {
        var isStart = _pointed is null;
        _pointed = new OverlayPlacement(center, bottom);
        var middle = snaps ? _pointed.MiddleOfScreen(height, screens) : null;
        return new OverlayPlacement(
            _across.Move(center, middle?.Center, elapsed, isStart, glides),
            _down.Move(bottom, middle?.Bottom, elapsed, isStart, glides));
    }

    /// <summary>Where it belongs when it is let go. It may still have to glide there.</summary>
    public OverlayPlacement Drop()
    {
        var pointed = _pointed ?? throw new InvalidOperationException("It has not been dragged.");
        var dropped = OverlayPlacement.Drop(
            _across.HeldAt ?? pointed.Center, _down.HeldAt ?? pointed.Bottom, height, screens);
        return _down.HeldAt is null ? dropped : dropped with { Alignment = OverlayAlignment.Middle };
    }

    /// <summary>One of the lines, for one direction.</summary>
    private sealed class Magnet
    {
        private const double CatchDistance = 32;
        private const double ReleaseDistance = 56;
        // Of a spring that does not swing over: it is there after about a quarter of a second.
        private const double Stiffness = 20;

        private double _line;
        // From 0, at the pointer, to 1, on the line.
        private double _pull;
        private double _speed;
        private bool _holds;

        public double? HeldAt => _holds ? _line : null;

        public double Move(double pointed, double? line, TimeSpan elapsed, bool isStart, bool glides)
        {
            if (_holds)
            {
                _holds = line == _line && Math.Abs(pointed - _line) <= ReleaseDistance;
            }

            if (!_holds && line is { } near && Math.Abs(pointed - near) <= CatchDistance)
            {
                if (near != _line)
                {
                    (_pull, _speed) = (0, 0);
                }

                (_line, _holds) = (near, true);
            }

            var target = _holds ? 1d : 0d;
            if (!glides || (isStart && _holds && Math.Abs(pointed - _line) < 1))
            {
                (_pull, _speed) = (target, 0);
            }
            else
            {
                Glide(target, elapsed.TotalSeconds);
            }

            return pointed + (_line - pointed) * _pull;
        }

        private void Glide(double target, double seconds)
        {
            var distance = _pull - target;
            var drive = _speed + Stiffness * distance;
            var decay = Math.Exp(-Stiffness * seconds);
            _pull = target + (distance + drive * seconds) * decay;
            _speed = (_speed - Stiffness * drive * seconds) * decay;
            if (Math.Abs(_pull - target) < 0.001 && Math.Abs(_speed) < 0.02)
            {
                (_pull, _speed) = (target, 0);
            }
        }
    }
}
