namespace Brindle.Client;

/// <summary>The figures at the head of the dashboard: each one number, worked out by the database.</summary>
/// <param name="Reserve">
/// What is set aside against the open claims. Nought for a caller the reserve is masked from: a
/// masked value reads as null, and a sum passes over a null.
/// </param>
public sealed record DeskTotals(int Open, int Overdue, int Unassigned, decimal? Reserve);

/// <summary>A region's line of the workload view.</summary>
public sealed record RegionLoad(string Region, int Open, int Unassigned, decimal Reserve);

/// <summary>The open claims of one kind of loss.</summary>
public sealed record LossShare(LossType Loss, int Claims, int Overdue, decimal? Claimed);

/// <summary>The payments at one stage.</summary>
public sealed record PaymentShare(PaymentStatus Status, int Payments, decimal Amount);

/// <summary>How many claims of one kind of loss a region has open.</summary>
public sealed record Exposure(string Region, LossType Loss, int Claims);

/// <summary>A declared catastrophe, from the industry feed.</summary>
public sealed record Catastrophe(string Code, string Name, LossType Loss, DateOnly DeclaredOn, string Region);

/// <summary>Something that happened on a claim: a note written, or a payment proposed.</summary>
public sealed record DeskEvent(int ClaimId, string Claim, DateTimeOffset At, string What);

/// <summary>Everything the dashboard shows, as one answer.</summary>
public sealed record Dashboard(
    DeskTotals Totals,
    IReadOnlyList<RegionLoad> Regions,
    IReadOnlyList<LossShare> Losses,
    IReadOnlyList<PaymentShare> Payments,
    IReadOnlyList<Catastrophe> Catastrophes,
    IReadOnlyList<Exposure> Exposures,
    IReadOnlyList<DeskEvent> Latest);

/// <summary>
/// The queries the dashboard makes. None of them brings a claim to the browser to be counted: every
/// figure is worked out where the rows are, over the rows the caller may read, and sent as a number.
/// </summary>
public static class DashboardQueries
{
    /// <summary>How many of the newest notes, and of the newest payments, the desk's feed is made from.</summary>
    public const int Newest = 6;

    /// <summary>
    /// The feed as it is shown: the newest of what the set operation answered, which has no order of
    /// its own a query could ask for.
    /// </summary>
    public static IReadOnlyList<DeskEvent> Feed(IEnumerable<DeskEvent> latest) =>
        [.. latest.OrderByDescending(_ => _.At).ThenBy(_ => _.What, StringComparer.Ordinal).Take(Newest)];

    static IQueryable<ClaimQueryModel> Open(this ScryQuery query) =>
        query.Matching(new());

    /// <summary>The workload view, a line for each region the caller may read.</summary>
    // begin-snippet: brindleView
    public static IQueryable<RegionLoad> Workload(this ScryQuery query) =>
        query
            .RegionWorkload
            .OrderBy(_ => _.Region)
            .Select(_ => new RegionLoad(_.Region, _.Open, _.Unassigned, _.Reserve));
    // end-snippet

    /// <summary>
    /// The open claims by kind of loss: how many, how many of them late, and what they add up to.
    /// </summary>
    /// <remarks>
    /// The moment is the caller's, sent as a value. The database is not asked what time it is, so
    /// the same question at the same moment has the same answer wherever it is asked from.
    /// </remarks>
    // begin-snippet: brindleGroupBy
    public static IQueryable<LossShare> OpenByLoss(this ScryQuery query, DateTimeOffset now) =>
        query
            .Open()
            .GroupBy(_ => _.LossType)
            .Select(_ => new LossShare(
                _.Key,
                _.Count(),
                _.Count(claim => claim.DueAt < now),
                _.Sum(claim => claim.ClaimedAmount)));
    // end-snippet

    /// <summary>Every payment the caller may read, by how far it has got.</summary>
    public static IQueryable<PaymentShare> PaymentsByStatus(this ScryQuery query) =>
        query
            .Payment
            .GroupBy(_ => _.Status)
            .Select(_ => new PaymentShare(_.Key, _.Count(), _.Sum(payment => payment.Amount)));

    /// <summary>The open claims by region and kind of loss together, which is what a catastrophe is declared for.</summary>
    // begin-snippet: brindleGroupByTwo
    public static IQueryable<Exposure> OpenByRegionAndLoss(this ScryQuery query) =>
        query
            .Open()
            .GroupBy(_ => new {Region = _.Region!.Code, _.LossType})
            .Select(_ => new Exposure(_.Key.Region, _.Key.LossType, _.Count()));
    // end-snippet

    /// <summary>
    /// The declared catastrophes, newest first. The feed is not a table: the server holds its rows
    /// in memory and answers this over them, and nothing here is written any differently for that.
    /// </summary>
    // begin-snippet: brindlePoco
    public static IQueryable<Catastrophe> Catastrophes(this ScryQuery query) =>
        query
            .CatastropheEvent
            .OrderByDescending(_ => _.DeclaredOn)
            .Select(_ => new Catastrophe(_.Code, _.Name, _.LossType, _.DeclaredOn, _.RegionCode));
    // end-snippet

    /// <summary>
    /// The newest notes and the newest payments, as one list. Two sources that have nothing in
    /// common but that each is something that happened to a claim at a moment.
    /// </summary>
    /// <remarks>
    /// Each side is cut to its newest few and given the one shape before the two are put together.
    /// The list that comes back has no order of its own, since its rows are no longer rows of
    /// either source, so whoever asked sorts it: see <see cref="ReadDashboard"/>.
    /// </remarks>
    // begin-snippet: brindleConcat
    public static IQueryable<DeskEvent> Latest(this ScryQuery query) =>
        query
            .ClaimNote
            .OrderByDescending(_ => _.WrittenAt)
            .Take(Newest)
            .Select(_ => new DeskEvent(_.ClaimId, _.Claim!.Number, _.WrittenAt, _.Text))
            .Concat(
                query
                    .Payment
                    .OrderByDescending(_ => _.ProposedAt)
                    .Take(Newest)
                    .Select(_ => new DeskEvent(_.ClaimId, _.Claim!.Number, _.ProposedAt, "Payment proposed to " + _.Payee)));
    // end-snippet

    /// <summary>The whole dashboard in one round trip.</summary>
    /// <param name="now">The moment a promise is late by.</param>
    // begin-snippet: brindleDashboard
    public static async Task<Dashboard> ReadDashboard(
        this ScryClient client,
        ScryQuery query,
        DateTimeOffset now,
        Cancel cancel = default)
    {
        // To the minute. The moment is part of what is asked, and so of the address it is asked by:
        // to the second, no two visits would ask the same thing, and nothing kept of one would serve
        // the next. A promise is made in days.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));

        // One batch. Each query says which part of the page it is for, which the Lens reads and
        // the server never sees.
        var asking = new Asking(client);

        // Four numbers. Each is a query that ends in an aggregate, so each comes back as one value.
        var open = asking.For("Headline", query.Open()).CountAsync(cancel);
        var overdue = asking.For("Headline", query.Open().Where(_ => _.DueAt < now)).CountAsync(cancel);
        var unassigned = asking.For("Headline", query.Open().Where(_ => _.AdjusterId == null)).CountAsync(cancel);
        var reserve = asking.For("Headline", query.Open()).SumAsync(_ => _.Reserve, cancel);

        var regions = asking.For("Regions", query.Workload()).ToListAsync(cancel);
        var losses = asking.For("Kinds of loss", query.OpenByLoss(now)).ToListAsync(cancel);
        var payments = asking.For("Payments", query.PaymentsByStatus()).ToListAsync(cancel);
        var catastrophes = asking.For("Catastrophes", query.Catastrophes()).ToListAsync(cancel);
        var exposures = asking.For("Catastrophes", query.OpenByRegionAndLoss()).ToListAsync(cancel);
        var latest = asking.For("Latest", query.Latest()).ToListAsync(cancel);

        await asking.SendAsync(cancel);

        return new(
            new(await open, await overdue, await unassigned, await reserve),
            await regions,

            // A grouped answer has no order the query can ask for, so the page's order is made here.
            [.. (await losses).OrderByDescending(_ => _.Claims).ThenBy(_ => _.Loss)],
            [.. (await payments).OrderBy(_ => _.Status)],
            await catastrophes,
            [.. (await exposures).OrderBy(_ => _.Region, StringComparer.Ordinal).ThenBy(_ => _.Loss)],
            Feed(await latest));
    }
    // end-snippet
}
