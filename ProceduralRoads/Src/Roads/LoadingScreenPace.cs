using System;

namespace ProceduralRoads;

/// <summary>
/// How often the loading screen is drawn while roads are built behind it: <see cref="Rate"/> frames a second, so that the processor
/// and the graphics share the machine's power and heat in the roads' favour. The game's own setting stands before and after, and
/// wherever somebody plays.
/// </summary>
internal sealed class LoadingScreenPace
{
    internal const int Rate = 30;

    private readonly Func<(int vsync, int rate)> _read;
    private readonly Action<int, int> _set;
    private (int vsync, int rate)? _own;

    /// <param name="read">The game's vertical sync count and frame cap now.</param>
    /// <param name="set">Sets both.</param>
    internal LoadingScreenPace(Func<(int vsync, int rate)> read, Action<int, int> set) { _read = read; _set = set; }

    /// <summary>Whether the screen is held to <see cref="Rate"/> now.</summary>
    internal bool Held => _own != null;

    /// <summary>One frame: <paramref name="building"/> is whether islands are built behind the loading screen, with nobody in the world.
    /// A game capped lower than <see cref="Rate"/> keeps its cap.</summary>
    internal void Frame(bool building)
    {
        if (building && _own == null)
        {
            var own = _read();
            _own = own;
            // A frame cap counts only without vertical sync.
            _set(0, own.vsync == 0 && own.rate > 0 ? Math.Min(own.rate, Rate) : Rate);
        }
        else if (!building && _own is var (vsync, rate))
        {
            _own = null;
            _set(vsync, rate);
        }
    }
}
