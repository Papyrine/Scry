using Scry;
using Scry.Generated;

namespace Brindle.Client;

/// <summary>That the desk is frozen, by whom and why. No row means it is open.</summary>
public sealed record FreezeNotice(string Reason, string StartedBy, DateTimeOffset StartedAt);

/// <summary>
/// What of a claim's file can change under somebody reading it: where the claim stands, and how much
/// is on file. Small enough to be sent every time it changes, and enough to say that it has.
/// </summary>
public sealed record ClaimPulse(
    ClaimStatus Status,
    decimal? Reserve,
    string? Adjuster,
    int Notes,
    int Payments,
    int Proposed,
    int Approved,
    int Issued,
    int Jobs);

/// <summary>
/// The queries a page holds open. Each is the LINQ it would be asked once with, ended in
/// <c>Live</c>: the server answers now, and again whenever the answer changes.
/// </summary>
public static class LiveQueries
{
    /// <summary>How much of the board's top is watched: what a screen shows without scrolling, and some.</summary>
    public const int Watched = 40;

    /// <summary>The freeze, for the banner across every page.</summary>
    // begin-snippet: brindleLiveFreeze
    public static ScryLiveQuery<FreezeNotice?> FreezeNow(this ScryQuery query) =>
        query
            .DeskFreeze
            .Select(_ => new FreezeNotice(_.Reason, _.StartedBy, _.StartedAt))
            .LiveFirstOrDefault();
    // end-snippet

    /// <summary>
    /// The top of the board as filtered, held open. The board itself is read a page at a time by
    /// cursor, which a live query is not; this says when the rows on screen are no longer the rows.
    /// </summary>
    // begin-snippet: brindleLiveBoard
    public static ScryLiveQuery<IReadOnlyList<WorkboardRow>> BoardNow(this ScryQuery query, BoardFilter filter) =>
        query
            .Board(filter)
            .Take(Watched)
            .Live();
    // end-snippet

    /// <summary>One claim's pulse: a row of counts that changes when anything on its file does.</summary>
    // begin-snippet: brindleLiveClaim
    public static ScryLiveQuery<ClaimPulse?> ClaimNow(this ScryQuery query, int id) =>
        query
            .Claim
            .Where(_ => _.Id == id)
            .Select(_ => new ClaimPulse(
                _.Status,
                _.Reserve,
                _.Adjuster!.Name,
                _.Notes.Count,
                _.Payments.Count,
                _.Payments.Count(payment => payment.Status == PaymentStatus.Proposed),
                _.Payments.Count(payment => payment.Status == PaymentStatus.Approved),
                _.Payments.Count(payment => payment.Status == PaymentStatus.Issued),
                _.Jobs.Count))
            .LiveFirstOrDefault();
    // end-snippet

    /// <summary>The desk's load by region, from the view, held open.</summary>
    public static ScryLiveQuery<IReadOnlyList<RegionLoad>> WorkloadNow(this ScryQuery query) =>
        query.Workload().Live();

    /// <summary>The newest notes and payments, held open.</summary>
    public static ScryLiveQuery<IReadOnlyList<DeskEvent>> LatestNow(this ScryQuery query) =>
        query.Latest().Live();
}
