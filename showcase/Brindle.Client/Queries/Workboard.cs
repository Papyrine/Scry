using Scry;
using Scry.Generated;
using Scry.Linq;

namespace Brindle.Client;

/// <summary>A claim as the workboard lists it.</summary>
public sealed record WorkboardRow(
    int Id,
    string Number,
    string Summary,
    LossType LossType,
    ClaimStatus Status,
    string? Customer,
    string? Adjuster,
    string Region,
    DateTimeOffset LodgedAt,
    DateTimeOffset DueAt,
    decimal? ClaimedAmount);

/// <summary>How far along the claims a board lists are.</summary>
public enum Stage
{
    /// <summary>Lodged, assessing or approved: still being worked.</summary>
    Open,

    /// <summary>Declined, settled or withdrawn.</summary>
    Closed,

    /// <summary>Open and closed together. Not the archive, which is on no list but its own.</summary>
    All,

    /// <summary>
    /// Closed long enough ago to have been archived. The model hides these from every query, and
    /// only a caller with <c>ReadArchive</c> is answered when a query asks to read past that.
    /// </summary>
    Archived
}

/// <summary>What a board is narrowed to. With nothing set it is every open claim.</summary>
/// <param name="Text">Part of a claim's number, of what happened, or of the customer's name.</param>
/// <param name="DueBefore">Only claims whose promise runs out before this. Now, for the ones already late.</param>
/// <param name="Region">Only one region's claims, by the region's id. For a caller who reads more than one.</param>
/// <param name="Channel">Only claims that reached Brindle this way.</param>
public sealed record BoardFilter(
    string Text = "",
    Stage Stage = Stage.Open,
    LossType? Loss = null,
    DateTimeOffset? DueBefore = null,
    int? Region = null,
    Channel? Channel = null);

/// <summary>The top of a board: its first page, and how many claims it lists in all.</summary>
public sealed record BoardStart(ScryPage<WorkboardRow> Page, int Total);

/// <summary>
/// The queries the workboard makes. Written here, once, and not in a page: the staff app, the ops
/// tool and the tests then ask the same question, and the list of what Brindle asks a server is one
/// that can be read, replayed against a new version of the contract, and measured.
/// </summary>
public static class WorkboardQueries
{
    /// <summary>
    /// How many claims a board asks for at a time, unless told otherwise: about two screens of rows,
    /// so that the next page is asked for before the last row of this one is reached.
    /// </summary>
    public const int PageSize = 25;

    /// <summary>
    /// The most a board asks for at once, when it is scrolled far past the rows it holds. A cursor
    /// says where a page starts and nothing about how long it is, so the page that closes a long
    /// gap can be a long one. No longer than the server allows any page to be.
    /// </summary>
    public const int LongestPage = 200;

    /// <summary>
    /// The claims a filter leaves, in no order. Whose claims they are is not said here: the server
    /// narrows every query to what the caller may read before any of this is applied.
    /// </summary>
    // begin-snippet: brindleBoardFilter
    public static IQueryable<ClaimQueryModel> Matching(this ScryQuery query, BoardFilter filter)
    {
        var claims = filter.Stage switch
        {
            Stage.Open => query.Claim.Where(_ =>
                _.Status == ClaimStatus.Lodged ||
                _.Status == ClaimStatus.Assessing ||
                _.Status == ClaimStatus.Approved),
            Stage.Closed => query.Claim.Where(_ =>
                _.Status == ClaimStatus.Declined ||
                _.Status == ClaimStatus.Settled ||
                _.Status == ClaimStatus.Withdrawn),

            // Past the model's filter, to the claims it hides. The server asks its own policy
            // whether this caller may, and answers 403 where not.
            Stage.Archived => query.Claim.IgnoreQueryFilters().Where(_ => _.Archived),
            _ => query.Claim
        };

        if (filter.Loss is { } loss)
        {
            claims = claims.Where(_ => _.LossType == loss);
        }

        if (filter.DueBefore is { } moment)
        {
            claims = claims.Where(_ => _.DueAt < moment);
        }

        if (filter.Region is { } region)
        {
            claims = claims.Where(_ => _.RegionId == region);
        }

        if (filter.Channel is { } channel)
        {
            claims = claims.Where(_ => _.Channel == channel);
        }

        // What was typed is a value in the request, never part of the query's text. The customer's
        // name is read through the policy, so a name the caller may not read matches nothing.
        var text = filter.Text.Trim();
        if (text.Length > 0)
        {
            claims = claims.Where(_ =>
                _.Number.Contains(text) ||
                _.Summary.Contains(text) ||
                _.Policy!.Policyholder!.Name.Contains(text));
        }

        return claims;
    }
    // end-snippet

    /// <summary>
    /// A board: the claims a filter leaves, soonest promise first.
    /// </summary>
    /// <remarks>
    /// Every filter comes before the ordering, and the ordering is two members of the claim itself,
    /// neither of which can be null. That is what lets the server hand back a cursor with each page:
    /// the next page is a seek to the row this one ended on, however far down the board it is.
    /// </remarks>
    // begin-snippet: brindleBoard
    public static IQueryable<WorkboardRow> Board(this ScryQuery query, BoardFilter filter) =>
        query
            .Matching(filter)
            .OrderBy(_ => _.DueAt)
            .ThenBy(_ => _.Id)
            .Select(_ => new WorkboardRow(
                _.Id,
                _.Number,
                _.Summary,
                _.LossType,
                _.Status,
                _.Policy!.Policyholder!.Name,
                _.Adjuster!.Name,
                _.Region!.Name,
                _.LodgedAt,
                _.DueAt,
                _.ClaimedAmount));
    // end-snippet

    /// <summary>The board with nothing narrowing it: every claim still being worked.</summary>
    public static IQueryable<WorkboardRow> OpenClaims(this ScryQuery query) =>
        query.Board(new());

    /// <summary>
    /// The top of a board. A page does not say how many rows there are beyond it, so the count is a
    /// query of its own, and the two go as one request.
    /// </summary>
    // begin-snippet: brindleBoardStart
    public static async Task<BoardStart> StartBoard(
        this ScryClient client,
        ScryQuery query,
        BoardFilter filter,
        int size = PageSize,
        Cancel cancel = default)
    {
        var asking = new Asking(client);
        var page = asking.For("Claims", query.Board(filter)).ToPageAsync(size);
        var total = asking.For("Claims", query.Matching(filter)).CountAsync();
        await asking.SendAsync(cancel);
        return new(await page, await total);
    }
    // end-snippet

    /// <summary>The page after the one a cursor came with.</summary>
    // begin-snippet: brindleBoardMore
    public static async Task<ScryPage<WorkboardRow>> MoreOfBoard(
        this ScryQuery query,
        BoardFilter filter,
        string cursor,
        int size = PageSize,
        Cancel cancel = default)
    {
        using (Purpose.Of("Claims"))
        {
            return await query
                .Board(filter)
                .ToPageAsync(size, cursor, cancel);
        }
    }
    // end-snippet
}
