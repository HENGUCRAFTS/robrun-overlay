using System;

namespace RobRunOverlay.Core;

/// <summary>
/// When to read the area around a resting mouse, for item boxes that TipFinder does not recognise (it handles the
/// usual ones at once). The game fades boxes in, and a stash can open under a mouse that is already still, so look
/// again soon, then now and then. After a find, one more look catches a name or price read while still fading.
/// </summary>
public sealed class HoverSchedule
{
    private static readonly int[] Search = { 250, 350, 500, 900 };   // ms between looks
    private const int Idle = 2500, Confirm = 350;

    private DateTime _next = DateTime.MinValue;
    private int _looks, _finds;

    /// <summary>The mouse moved, or something was clicked: start over.</summary>
    public void Restart(DateTime now) { _looks = _finds = 0; _next = now.AddMilliseconds(Search[0]); }

    public bool Due(DateTime now) => now >= _next;

    public void Looked(DateTime now, bool found)
    {
        if (found) { _finds++; _looks = 0; _next = _finds >= 2 ? DateTime.MaxValue : now.AddMilliseconds(Confirm); return; }
        _finds = 0; _looks++;
        _next = now.AddMilliseconds(_looks < Search.Length ? Search[_looks] : Idle);
    }
}
