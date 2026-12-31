using System;
using System.Collections.Generic;

namespace RobRunOverlay.Core;

/// <summary>
/// What changed in each published version, newest first, shown on the Home page. Short and plain: two or three lines
/// a player understands. The self-test fails when the version being built has no notes here.
/// </summary>
public static class PatchNotes
{
    public sealed record Note(string Version, DateOnly Date, params string[] Lines);

    public static readonly IReadOnlyList<Note> All = new Note[]
    {
        new("0.3.4", new(2026, 12, 31),
            "The collection list sits below the random event message",
            "New: press N to hide or show the list. Change the key on the Collections page"),
        new("0.3.3", new(2026, 12, 31),
            "Fenced money is at risk until you stash it",
            "Put it on your laundry table or in Lenny's stash and your net goes up",
            "Table money is no longer counted twice when you open a shop",
            "New versions are found within 15 minutes"),
        new("0.3.2", new(2026, 12, 31),
            "Weed farm: no made-up tables, one harvest restarts one table",
            "Collection Table: your set shows up at once, no pointing needed",
            "Buying, selling and the laundry table show in your net at once",
            "The farm panel no longer pops up away from your farm"),
        new("0.3.1", new(2026, 12, 30),
            "The collection list now sits under the session bar",
            "Point at an item in your Collection Table and the list fills itself in"),
        new("0.3.0", new(2026, 12, 30),
            "New: a collection shopping list on your screen (Ctrl+Shift+L)",
            "Bigger tables and icons on the Weed farm page",
            "The overlay now has sharp corners and sits right at the edge of the screen",
            "One popup after your last harvest, with how many tables you took"),
        new("0.2.7", new(2026, 12, 30),
            "Fixed the weed timer not starting by itself when you harvest"),
        new("0.2.6", new(2026, 12, 30),
            "This window now opens when you start the overlay",
            "Added patch notes",
            "The X now asks if you want to exit or minimize"),
        new("0.2.5", new(2026, 12, 30),
            "The weed timer now starts by itself when you harvest",
            "Tables that are still growing keep their time"),
        new("0.2.4", new(2026, 12, 29),
            "Fixed a bug where opening a shop as a civilian took money off your total",
            "Repaired saved sessions that had the wrong total"),
        new("0.2.3", new(2026, 12, 29),
            "Item cards show up faster and stay open longer",
            "Fixed the weed panel popping up while looting",
            "The code is now open source"),
        new("0.2.0", new(2026, 12, 29),
            "First public version",
            "Item cards, key info, money tracker and weed timer",
            "Updates itself"),
    };
}
