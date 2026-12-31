using System;
using System.Collections.Generic;
using System.Linq;

namespace RobRunOverlay.Core;

/// <summary>
/// Turns readings of the player's cash into earned / spent entries.
/// The balance in shops is ALL cash: what is carried plus what lies on the laundry table. So <see cref="Session.LastCash"/>
/// is that total, and putting money on the table only shows it is there: when the table holds more than the known total,
/// the difference was earned out of sight. Some shops in town show the carried part alone.
/// What was earned and is still carried is at risk (<see cref="Session.Unsecured"/>): it joins the net when it lies on the table
/// or in Lenny's Cash Stash, or when it is spent.
/// The stash is part of <see cref="Session.LastCash"/> as well. Whether shops count it in their balance is found out from the
/// figures themselves (<see cref="Session.StashApart"/>).
/// A reading only counts once the same value is read twice (OCR flukes never get logged).
/// Money already logged another way since the last reading (fence sales, manual entries) is subtracted,
/// so nothing is counted twice. A change while an ATM screen was open is a bank transfer, not spending.
/// A balance of $0 is never taken as your wallet: as a civilian you carry $0, so shops show $0 while your real cash is
/// untouched. If you truly spent the last dollar, the next balance above $0 still brings the total right.
/// Pure logic: the engine feeds it readings, the self-test feeds it sequences.
/// </summary>
public sealed class CashTracker
{
    private long? _candidate, _deskCandidate, _stashCandidate;
    private bool _zeroSeen;             // so "$0 on screen" is written to the log once, not on every read
    private DateTime _deskAt = DateTime.MinValue, _stashAt = DateTime.MinValue, _shopAt = DateTime.MinValue;
    private long _hidden;               // on the table and left out of the balance this shop shows

    /// <summary>A gap this long between two readings means a new play session: start over instead of logging the jump.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(3);

    public void Reset() { _candidate = null; _deskCandidate = _stashCandidate = null; _zeroSeen = false; _deskAt = _stashAt = _shopAt = DateTime.MinValue; _hidden = 0; }

    private static bool Known(Session s, DateTime now) => s.LastCash != null && s.LastCashAt is DateTime at && now - at <= Stale;

    /// <summary>
    /// The laundry table's Storage: the cash the player has put there. Laundering lets it drop bit by bit; that money goes to
    /// the bank and is still the player's, so it leaves the cash without being spent. Cash taken back out stays cash.
    /// </summary>
    /// <param name="taken">TAKE was clicked since the last reading.</param>
    /// <param name="sure">Already read twice.</param>
    public Result? ObserveDesk(Session s, long value, DateTime now, bool taken = false, bool sure = false)
    {
        if (value < 0) return null;
        if (!sure && _deskCandidate != value) { _deskCandidate = value; return null; }
        _deskCandidate = value;
        bool sameVisit = now - _deskAt < TimeSpan.FromSeconds(6), known = Known(s, now);
        _deskAt = now;
        long? last = s.LastDesk; long total = (s.LastCash ?? 0) + s.LoggedSince, before = s.CashAtDesk ?? total;
        s.LastDesk = value;
        long stash = s.LastStash ?? 0;
        long risk = s.Unsecured;
        string Placed(long put, long left) => risk > left ? $"Secured {Fmt.Full(risk - left)} on the laundry table" : $"Put {Fmt.Full(put)} on the laundry table, already in your net";
        try
        {
            if (known && value + stash > total)
            {
                s.LastCash = value + stash; s.LoggedSince = 0; s.CashToPickUp = 0;
                return new Result(MoneyKind.Income, value + stash - total, OnTable);
            }
            if (last is not long prev) return new Result(null, 0, $"Laundry table: {Fmt.Full(value)} on it");
            if (value == prev) return null;
            if (value > prev)
            {
                long put = value - prev;
                s.Unsecured = Math.Max(0, s.Unsecured - put);
                s.CashToPickUp = Math.Max(0, s.CashToPickUp - put);
                if (known) return new Result(null, 0, Placed(put, Settle(s)));
                // No balance seen yet to compare with: all but a logged sale is new.
                long logged = Math.Clamp(s.LoggedSince, 0, put);
                s.LoggedSince -= logged;
                return put > logged ? new Result(MoneyKind.Income, put - logged, OnTable) : new Result(null, 0, Placed(put, s.Unsecured));
            }
            // Less than before: taken out, paid with in a shop (then the total went down as well), or laundered. One round of laundering is a few thousand at most.
            long gone = prev - value;
            if (taken || sameVisit && gone >= 10_000) return new Result(null, 0, $"Took {Fmt.Full(gone)} from the laundry table");
            long laundered = known ? Math.Clamp(gone - Math.Max(0, before - total), 0, total - value - stash) : 0;
            if (laundered > 0) { s.LastCash -= laundered; s.CashAdjusted = true; }
            return null;
        }
        finally { if (known) Settle(s); s.CashAtDesk = known ? s.LastCash!.Value + s.LoggedSince : null; }
    }

    /// <summary>No more can be at risk than is carried. Shops take carried cash first; when it does not reach, the rest came off the table. Returns what is still at risk.</summary>
    private static long Settle(Session s)
    {
        if (s.LastCash is not long cash) return s.Unsecured;
        long total = Math.Max(0, cash + s.LoggedSince);
        if (s.LastStash > total) s.LastStash = total;
        if (s.LastDesk > total - (s.LastStash ?? 0)) { s.LastDesk = total - (s.LastStash ?? 0); s.CashAtDesk = total; }
        return s.Unsecured = Math.Clamp(s.Unsecured, 0, total - (s.LastDesk ?? 0) - (s.LastStash ?? 0));
    }

    /// <summary>
    /// Lenny's Cash Stash: nobody else can take what is in there, so it counts like the laundry table. Nothing is laundered,
    /// so less in it means it was taken out.
    /// </summary>
    public Result? ObserveStash(Session s, long value, DateTime now, bool sure = false)
    {
        if (value < 0) return null;
        if (!sure && _stashCandidate != value) { _stashCandidate = value; return null; }
        _stashCandidate = value;
        bool sameVisit = now - _stashAt < TimeSpan.FromSeconds(6), known = Known(s, now);
        _stashAt = now;
        long? last = s.LastStash; long total = (s.LastCash ?? 0) + s.LoggedSince, desk = s.LastDesk ?? 0, risk = s.Unsecured;
        s.LastStash = value;
        if (last is not long prev)
        {
            if (known && value > 0)
            {
                // The first look at it, before anything was moved: it was there already, so it is no income.
                s.StashApart ??= LeftOut(s, total);
                if (s.StashApart == true || value + desk > total) { s.LastCash += value; if (s.CashAtDesk != null) s.CashAtDesk += value; }
                Settle(s);
            }
            return new Result(null, 0, $"Lenny's stash: {Fmt.Full(value)} in it");
        }
        if (value == prev) return null;
        if (value < prev) return sameVisit ? new Result(null, 0, $"Took {Fmt.Full(prev - value)} from Lenny's stash") : null;

        long put = value - prev;
        s.Unsecured = Math.Max(0, s.Unsecured - put);
        s.CashToPickUp = Math.Max(0, s.CashToPickUp - put);
        long fresh;                         // more than was known to be carried
        if (known) { fresh = Math.Max(0, value + desk - total); s.LastCash += fresh; if (s.CashAtDesk != null) s.CashAtDesk += fresh; Settle(s); }
        else { long logged = Math.Clamp(s.LoggedSince, 0, put); s.LoggedSince -= logged; fresh = put - logged; }
        if (fresh > 0) return new Result(MoneyKind.Income, fresh, InStash);
        return new Result(null, 0, risk > s.Unsecured ? $"Secured {Fmt.Full(risk - s.Unsecured)} in Lenny's stash" : $"Put {Fmt.Full(put)} in Lenny's stash, already in your net");
    }

    /// <summary>
    /// Does a shop's balance leave the stash out? Then all of it, but for the table, is carried, and the bag's value (which counts
    /// the cash in it) is at least that much. When the stash is counted, the bag holds that much less.
    /// </summary>
    private static bool LeftOut(Session s, long shown)
    {
        long carried = shown - (s.LastDesk ?? 0);
        return s.LastStash > carried || s.LastBagValue + s.CashToPickUp >= carried;
    }

    public const string InStash = "Put in Lenny's stash";

    /// <summary>A fence deal: the money lies on the table beside the fence, then in the bag. Not safe yet.</summary>
    public static void NoteSale(Session s, long amount) { s.Unsecured += amount; s.CashToPickUp += amount; }

    /// <summary>What money put on the laundry table is called in the list.</summary>
    public const string OnTable = "Put on the laundry table";

    /// <summary>Called when money is logged by something other than the tracker itself.</summary>
    public static void NoteLogged(Session s, MoneyKind kind, long amount) => s.LoggedSince += kind == MoneyKind.Income ? amount : -amount;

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

        // Carried cash alone? It is when exactly the money on the table is missing. Then that holds for as long as this shop is open.
        if (now - _shopAt > TimeSpan.FromSeconds(10)) _hidden = 0;
        _shopAt = now;
        long table = _session.LastDesk ?? 0, stash = _session.LastStash ?? 0;
        if (stash > 0) _session.StashApart ??= LeftOut(_session, value);
        if (Known(_session, now) && table + stash > 0)
        {
            long expected = _session.LastCash!.Value + _session.LoggedSince, apart = _session.StashApart == true ? stash : 0;
            if (value + apart == expected) _hidden = 0;
            else if (table > 0 && value + apart + table == expected) _hidden = table;
            else if (stash > 0 && value + stash - apart == expected) { _hidden = 0; _session.StashApart = apart == 0; }      // the other way round after all
        }
        value += _hidden + (_session.StashApart == true ? stash : 0);

        var last = _session.LastCash;
        bool stale = !Known(_session, now);
        _session.LastCash = value; _session.LastCashAt = now;
        long logged = _session.LoggedSince;
        _session.LoggedSince = 0;
        if (last is not long prev || stale) { Settle(_session); return new Result(null, 0, $"Cash tracking from {Fmt.Full(value)}"); }

        long delta = value - prev, residual = delta - logged;
        if (residual > 0 && !atmRecent) _session.Unsecured += residual;
        Settle(_session);
        if (residual == 0) return null;
        if (atmRecent) return new Result(null, 0, $"Bank transfer {(delta > 0 ? "+" : "−")}{Fmt.Full(Math.Abs(delta))} ignored");
        if (residual > 0) return new Result(MoneyKind.Income, residual, fenceRecent ? "Fence sale" : "Cash in");
        return new Result(MoneyKind.Expense, -residual, string.IsNullOrWhiteSpace(place) ? "Spent" : Title(place));
    }

    /// <summary>
    /// 0.3.2 took money put on the table off the balance, so its last figure is too low by an unknown amount: start from the next one.
    /// </summary>
    public static bool Upgrade(Session s)
    {
        if (s.CashCountsTable) return false;
        s.CashCountsTable = true;
        if (!s.DeskMoves) return false;
        s.DeskMoves = false; s.LastCash = null; s.LastCashAt = null;
        return true;
    }

    /// <summary>
    /// Repairs a session saved before 0.2.4, where a civilian's $0 was logged as spending everything and the real
    /// balance coming back as income. Walks the wallet back from the last balance: spending that ends on exactly $0 is
    /// such a drop. It is removed, and what came back is replaced by the real change in between. Returns how many.
    /// </summary>
    public static int RepairZeroDrops(Session s)
    {
        if (s.CashAdjusted || s.LastCash is not long bal) return 0;       // later versions do not have the fault
        int repaired = 0;
        MoneyEvent? next = null;            // the wallet entry after the one being looked at
        foreach (var e in s.Events.AsEnumerable().Reverse().ToList())
        {
            if (e.Source == "Laundered cash") continue;         // was logged besides the balance, not from it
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
