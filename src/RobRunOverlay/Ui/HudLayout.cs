using System;
using System.Windows;

namespace RobRunOverlay.Ui;

/// <summary>Where the fixed parts of the overlay go. Rect.Empty = not showing. ListScale = extra shrink so the list fits.</summary>
public readonly record struct HudSpots(Rect Session, Rect Timer, Rect Farm, Rect List, double ListScale);

/// <summary>
/// Placement of the session bar, harvest countdown, farm panel and collection list, as plain maths.
/// The bar sits in the top right corner with the list further down that side, the farm panel against the left side under the game's minimap.
/// </summary>
public static class HudLayout
{
    // The game's own HUD on the left side, measured on screenshots, in 1080p pixels. It scales with the screen height.
    /// <summary>Just under the minimap.</summary>
    public const double PanelTop = 228;
    /// <summary>Top of the team list (health bars and voice). Never covered.</summary>
    public const double TeamTop = 850;
    /// <summary>The list starts here, under the game's message about a random event (137 to 216, by the right edge). Kept free all the time, so the list never jumps.</summary>
    public const double ListTop = 224;
    /// <summary>Between the session bar, folded out, and the list.</summary>
    public const double Gap = 6;
    /// <summary>The list ends above the game's own row of weapon slots.</summary>
    public const double SlotsTop = 960;

    /// <summary>
    /// Left side of the hover card: beside the game's item box, on the side away from the mouse, so it never lands on the
    /// item being pointed at. The other side when there is no room.
    /// </summary>
    public static double CardLeft(double boxLeft, double boxRight, double? mouse, double width, double screen, double gap)
    {
        double right = boxRight + gap, left = boxLeft - gap - width;
        bool fitsRight = right + width <= screen - 4, fitsLeft = left >= 4;
        bool wantLeft = mouse > (boxLeft + boxRight) / 2;
        if (wantLeft ? fitsLeft : !fitsRight && fitsLeft) return left;
        return fitsRight ? right : Math.Max(4, screen - width - 4);
    }

    /// <param name="screen">The game's area.</param>
    /// <param name="ui">How much the cards are scaled up from 1080p.</param>
    /// <param name="px">Screen pixels per unit: everything lands on whole pixels, so 1 px lines stay sharp and flush sides stay flush.</param>
    /// <remarks>Sizes are the cards' sizes with <paramref name="ui"/> applied; null = not showing.</remarks>
    public static HudSpots Place(Size screen, double ui, Size? session, Size? timer, Size? farm, Size? list, double px = 1)
    {
        double Snap(double v) => Math.Round(v * px) / px;
        double Up(double v) => Math.Ceiling(Math.Round(v * px, 3)) / px;
        double hud = screen.Height / 1080.0;

        // One bar, right to left from the corner.
        Rect TopRight(Size? s, double right) => s is { } z ? new Rect(right - Up(z.Width), 0, Up(z.Width), Up(z.Height)) : Rect.Empty;
        var session1 = TopRight(session, screen.Width);
        var timer1 = TopRight(timer, session1.IsEmpty ? screen.Width : session1.Left);

        double top = Snap(PanelTop * hud), team = TeamTop * hud;
        var farm1 = Rect.Empty;
        if (farm is { } f)
        {
            double h = Up(f.Height);
            farm1 = new Rect(0, Math.Max(0, Math.Min(top, Math.Floor((team - h) * px) / px)), Up(f.Width), h);
        }

        var list1 = Rect.Empty; double scale = 1;
        if (list is { Height: > 0 } l)
        {
            // Under the event message, or the session bar when that is folded out and longer. Flush against the right edge.
            double bar = Math.Max(session1.IsEmpty ? 0 : session1.Bottom, timer1.IsEmpty ? 0 : timer1.Bottom);
            double y = Math.Max(Snap(ListTop * hud), bar > 0 ? bar + Up(Gap * ui) : 0);
            scale = Math.Clamp((SlotsTop * hud - y) / l.Height, 0.05, 1);
            double h = Up(l.Height * scale), w = Up(l.Width * scale);
            list1 = new Rect(screen.Width - w, y, w, h);
        }
        return new HudSpots(session1, timer1, farm1, list1, scale);
    }
}
