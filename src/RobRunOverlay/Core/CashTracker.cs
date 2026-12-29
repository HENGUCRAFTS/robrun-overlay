using System;
using System.Collections.Generic;

namespace RobRunOverlay.Core;

/// <summary>
/// Turns readings of the on-screen cash balance into earned / spent entries.
/// A reading only counts once the same value is read twice in a row (OCR flukes never get logged).
/// Money already logged another way since the last reading (fence sales, manual entries) is subtracted,
/// so nothing is counted twice. A change while an ATM screen was open is a bank transfer, not spending.
/// Pure logic: the engine feeds it readings, the self-test feeds it sequences.
/// </summary>
public sealed class CashTracker
{
    private long? _candidate, _deskCandidate;
    private long _loggedSince;          // signed: income +, expense −, logged since the last confirmed reading

    /// <summary>A gap this long between two readings means a new play session: start over instead of logging the jump.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(3);

    public void Reset() { _candidate = null; _deskCandidate = null; _loggedSince = 0; }

    /// <summary>
    /// The laundering desk's storage. More clean money in it is income. Less means you took cash out: that is
    /// a transfer to your wallet, so it is held back and cancels the wallet's rise when the wallet is next seen.
    /// </summary>
    public Result? ObserveDesk(Session s, long value)
    {
        if (value < 0) return null;
        if (_deskCandidate != value) { _deskCandidate = value; return null; }
        var last = s.LastDesk;
        s.LastDesk = value;
        if (last is not long prev) return new Result(null, 0, $"Desk storage tracking from {Fmt.Full(value)}");
        if (value == prev) return null;
        if (value > prev) return new Result(MoneyKind.Income, value - prev, "Laundered cash");
        s.PendingTransfer += prev - value;
        return new Result(null, 0, $"Took {Fmt.Full(prev - value)} from the desk");
    }

    /// <summary>Called when money is logged by something other than the tracker itself.</summary>
    public void NoteLogged(MoneyKind kind, long amount) => _loggedSince += kind == MoneyKind.Income ? amount : -amount;

    public sealed record Result(MoneyKind? Kind, long Amount, string Note);

    /// <summary>Feed one reading. Returns what to log (Kind null = nothing to log, Note says why).</summary>
    public Result? Observe(Session _session, long value, DateTime now, bool atmRecent, bool fenceRecent, string? place)
    {
        if (value < 0) return null;
        if (_candidate != value) { _candidate = value; return null; }      // needs a second identical read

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
        if (residual > 0 && _session.PendingTransfer > 0)
        {
            long moved = Math.Min(residual, _session.PendingTransfer);
            _session.PendingTransfer -= moved; residual -= moved;
            if (residual == 0) return new Result(null, 0, $"{Fmt.Full(moved)} from the desk reached your wallet");
        }
        if (residual > 0) return new Result(MoneyKind.Income, residual, fenceRecent ? "Fence sale" : "Cash in");
        return new Result(MoneyKind.Expense, -residual, string.IsNullOrWhiteSpace(place) ? "Spent" : Title(place));
    }

    private static string Title(string s) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());
}
