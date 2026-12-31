using System;

namespace RobRunOverlay.Core;

/// <summary>
/// When to read the whole window. What the overlay follows (cash, the laundry table, grow tables, boosts, fence deals)
/// only changes when the player opens something, clicks or presses a key, so each of those sets off a few quick reads.
/// In between, one now and then is enough. Pure logic, no clock of its own.
/// </summary>
public sealed class ReadPlan
{
    /// <summary>Milliseconds after a click: the first is often in time already, the later ones wait for the server or a window sliding in.</summary>
    private static readonly int[] Busy = { 40, 230, 480, 850, 1300 }, Calm = { 120, 700 };
    /// <summary>Never closer together than this, however fast the player clicks.</summary>
    public const int Gap = 180;
    public const int Idle = 1300;

    private DateTime _from = DateTime.MinValue, _last = DateTime.MinValue, _again = DateTime.MaxValue;
    private int[] _at = Array.Empty<int>();
    private int _next, _agains;

    /// <param name="busy">Something with money or plants is open, or a window just opened: look closely.</param>
    public void Poke(DateTime now, bool busy) { _from = now; _at = busy ? Busy : Calm; _next = 0; _agains = 0; }

    /// <summary>Something new was read once: look again right away to be sure. A few times at most, so a flickering word cannot keep it going.</summary>
    public void Again(DateTime now) { if (_agains++ < 4) _again = now; }

    public bool Due(DateTime now, int idle = Idle)
    {
        double since = (now - _last).TotalMilliseconds;
        if (since < 0) return true;                       // the clock was set back
        if (since < Gap) return false;
        return since >= idle || now >= _again || _next < _at.Length && (now - _from).TotalMilliseconds >= _at[_next];
    }

    public void Started(DateTime now)
    {
        if (_next >= _at.Length && now < _again) _agains = 0;
        _last = now; _again = DateTime.MaxValue;
        while (_next < _at.Length && (now - _from).TotalMilliseconds >= _at[_next]) _next++;
    }
}
