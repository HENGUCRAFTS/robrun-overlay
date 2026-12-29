using System;
using System.IO;
using System.Linq;
using RobRunOverlay.Core;

namespace RobRunOverlay.Tests;

internal static class SessionTests
{
    /// <summary>New session on every launch; the last one can be resumed after a crash.</summary>
    public static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "rro-session-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var s = new Store(dir);
            check("session: empty session is not archived on launch", !s.StartNewOnLaunch() && s.Settings.LastSessionFile == null, s.Settings.LastSessionFile ?? "");

            var start = DateTime.Now.AddHours(-3);
            s.Session = new Session { Start = start };
            s.Session.Events.Add(new MoneyEvent { Time = start.AddMinutes(30), Kind = MoneyKind.Income, Amount = 100_000, Source = "Fence" });
            s.Session.Events.Add(new MoneyEvent { Time = start.AddMinutes(50), Kind = MoneyKind.Expense, Amount = 20_000, Source = "Black Market" });
            s.Save();
            s.Session.LastSeen = start.AddHours(1);            // "crashed" an hour in
            File.WriteAllText(Path.Combine(dir, "session-current.json"), System.Text.Json.JsonSerializer.Serialize(s.Session));

            var s2 = new Store(dir);                             // next launch
            bool archived = s2.StartNewOnLaunch();
            check("session: launch archives the open session", archived && s2.Settings.LastSessionFile != null && File.Exists(Path.Combine(dir, "sessions", s2.Settings.LastSessionFile!)), s2.Settings.LastSessionFile ?? "null");
            check("session: launch starts empty", s2.Session.Events.Count == 0 && (DateTime.Now - s2.Session.Start).TotalMinutes < 1, s2.Session.Events.Count.ToString());
            check("session: last one can be peeked", s2.PeekLast() is { } pk && pk.Net == 80_000, s2.PeekLast()?.Net.ToString() ?? "null");

            s2.Session.Events.Add(new MoneyEvent { Time = DateTime.Now, Kind = MoneyKind.Income, Amount = 5_000, Source = "Fence" });
            string file = s2.Settings.LastSessionFile!;
            bool ok = s2.ResumeLast();
            check("session: resume brings it back with new money added", ok && s2.Session.Start == start && s2.Session.Events.Count == 3 && s2.Session.Net == 85_000, $"{ok} {s2.Session.Events.Count} {s2.Session.Net}");
            double gap = s2.Session.PausedMinutes;
            check("session: resume leaves the downtime out of the clock", gap > 115 && gap < 125 && s2.Session.Elapsed.TotalMinutes is > 55 and < 65, $"paused {gap:0} elapsed {s2.Session.Elapsed.TotalMinutes:0}");
            check("session: resumed file is removed, nothing left to resume", !File.Exists(Path.Combine(dir, "sessions", file)) && s2.Settings.LastSessionFile == null && !s2.ResumeLast(), file);
            check("session: save stamps LastSeen", s2.Session.LastSeen is DateTime ls && (DateTime.Now - ls).TotalSeconds < 30, s2.Session.LastSeen?.ToString() ?? "null");

            var s3 = new Store(dir);                             // the resumed session survives a restart as "last"
            s3.StartNewOnLaunch();
            check("session: resumed session is archived again on the next launch", s3.PeekLast() is { } p3 && p3.Events.Count == 3 && p3.PausedMinutes > 100, s3.PeekLast()?.Events.Count.ToString() ?? "null");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
