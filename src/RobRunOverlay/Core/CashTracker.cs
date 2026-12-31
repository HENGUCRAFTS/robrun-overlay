using System;
using System.Collections.Generic;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>
/// Turns readings of the on-screen cash balance into earned / spent entries.
/// A reading only counts once the same value is read twice (OCR flukes never get logged).
/// Money already logged another way since the last reading (fence sales, manual entries) is subtracted,
/// so nothing is counted twice. A change while an ATM screen was open is a bank transfer, not spending.
/// A balance of $0 is never taken as your wallet: as a civilian you carry $0, so shops show $0 while your real cash is
/// untouched. If you truly spent the last dollar, the next balance above $0 still brings the total right.
/// Pure logic: the engine feeds it readings, the self-test feeds it sequences.
/// </summary>
public sealed class CashTracker
{
    private long? _candidate, _deskCandidate;
    private bool _zeroSeen;             // so "$0 on screen" is written to the log once, not on every read
    private DateTime _deskAt = DateTime.MinValue;   // when the laundry table was last read
    private long _loggedSince;          // signed: income +, expense −, logged since the last confirmed reading

    /// <summary>A gap this long between two readings means a new play session: start over instead of logging the jump.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(3);

    public void Reset() { _candidate = null; _deskCandidate = null; _loggedSince = 0; _zeroSeen = false; _deskAt = DateTime.MinValue; }

    /// <summary>
    /// The laundry table's Storage: the cash the player has put there. Putting money in moves it from the wallet; the part
    /// the wallet was not yet known to have is new money, so that is income. Laundering lets the figure drop bit by bit:
    /// that money goes to the bank and is still the player's, so it is left out. Only cash taken back out returns to the wallet.
    /// </summary>
    /// <param name="taken">TAKE was just clicked.</param>
    /// <param name="sure">Already read twice.</param>
    public Result? ObserveDesk(Session s, long value, DateTime now, bool taken = false, bool sure = false)
    {
        if (value < 0) return null;
        if (!sure && _deskCandidate != value) { _deskCandidate = value; return null; }
        _deskCandidate = value;
        bool sameVisit = now - _deskAt < TimeSpan.FromSeconds(6);
        _deskAt = now;
        var last = s.LastDesk;
        s.LastDesk = value;
        if (last is not long prev) return new Result(null, 0, $"Laundry table: {Fmt.Full(value)} on it");
        if (value == prev) return null;
        bool known = s.LastCash != null && s.LastCashAt is DateTime at && now - at <= Stale;
        if (value < prev)
        {
            // One round of laundering is a few thousand at most.
            if (!sameVisit || !taken && prev - value < 10_000) return null;
            if (known) Wallet(s, prev - value);
            return new Result(null, 0, $"Took {Fmt.Full(prev - value)} from the laundry table");
        }
        long put = value - prev, had = Math.Clamp((known ? s.LastCash!.Value : 0) + _loggedSince, 0, put);
        if (known && had > 0) Wallet(s, -had);
        else if (!known) _loggedSince -= had;       // a fence sale carried straight here
        return put > had ? new Result(MoneyKind.Income, put - had, "Put on the laundry table")
                         : new Result(null, 0, $"Put {Fmt.Full(put)} on the laundry table, already in your net");
    }

    /// <summary>Money that moved in or out of the wallet without being earned or spent.</summary>
    private void Wallet(Session s, long by)
    {
        long now = s.LastCash!.Value + by;
        if (now < 0) { _loggedSince += now; now = 0; }     // what is left was logged since, such as a fence sale
        s.LastCash = now; s.DeskMoves = true;
    }

    /// <summary>Called when money is logged by something other than the tracker itself.</summary>
    public void NoteLogged(MoneyKind kind, long amount) => _loggedSince += kind == MoneyKind.Income ? amount : -amount;

    public sealed record Result(MoneyKind? Kind, long Amount, string Note);

    /// <summary>Feed one reading. Returns what to log (Kind null = nothing to log, Note says why).</summary>
    public Result? Observe(Session _session, long value, DateTime now, bool atmRecent, bool fenceRecent, string? place, bool sure = false)
    {
        if (value < 0) return null;
        if (value == 0)
        {
            bool first = !_zeroSeen;
            _zeroSeen = true; _candidate = null;
            return first ? new Result(null, 0, "$0 on screen, not counted (civilian)") : null;
        }
        _zeroSeen = false;
        if (!sure && _candidate != value) { _candidate = value; return null; }      // needs a second identical read
        _candidate = value;

        var last = _session.LastCash;
        bool stale = _session.LastCashAt is not DateTime at || now - at > Stale;
        _session.LastCash = value; _session.LastCashAt = now;
        if (last is not long prev || stale)
        {
            _loggedSince = 0;
            return new Result(null, 0, $"Cash tracking from {Fmt.Full(value)}");
        }
        if (value == prev) return null;

        long delta = value - prev;
        long residual = delta - _loggedSince;
        _loggedSince = 0;
        if (atmRecent) return new Result(null, 0, $"Bank transfer {(delta > 0 ? "+" : "−")}{Fmt.Full(Math.Abs(delta))} ignored");
        if (residual == 0) return null;
        if (residual > 0) return new Result(MoneyKind.Income, residual, fenceRecent ? "Fence sale" : "Cash in");
        return new Result(MoneyKind.Expense, -residual, string.IsNullOrWhiteSpace(place) ? "Spent" : Title(place));
    }

    /// <summary>
    /// Repairs a session saved before 0.2.4, where a civilian's $0 was logged as spending everything and the real
    /// balance coming back as income. Walks the wallet back from the last balance: spending that ends on exactly $0 is
    /// such a drop. It is removed, and what came back is replaced by the real change in between. Returns how many.
    /// </summary>
    public static int RepairZeroDrops(Session s)
    {
        if (s.DeskMoves || s.LastCash is not long bal) return 0;       // later versions do not have the fault
        int repaired = 0;
        MoneyEvent? next = null;            // the wallet entry after the one being looked at
        foreach (var e in s.Events.AsEnumerable().Reverse().ToList())
        {
            if (e.Source is "Laundered cash" or "Put on the laundry table") continue;         // goes to the desk, not the wallet
            long before = e.Kind == MoneyKind.Income ? bal - e.Amount : bal + e.Amount;
            if (before < 0) break;                              // a bank or desk transfer in between: nothing known before it
            if (bal == 0 && e is { Kind: MoneyKind.Expense, Auto: true } && next is null or { Kind: MoneyKind.Income, Auto: true })
            {
                s.Events.Remove(e);
                if (next == null) s.LastCash = before;
                else
                {
                    long change = next.Amount - e.Amount;
                    if (change == 0) s.Events.Remove(next);
                    else if (change > 0) next.Amount = change;
                    else { next.Kind = MoneyKind.Expense; next.Amount = -change; next.Source = "Spent"; }
                }
                repaired++;
                bal = before;
                continue;
            }
            next = e; bal = before;
        }
        if (s.LastCash == 0) { s.LastCash = null; s.LastCashAt = null; }     // $0 is no starting point either
        return repaired;
    }

    private static string Title(string s) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());
}
