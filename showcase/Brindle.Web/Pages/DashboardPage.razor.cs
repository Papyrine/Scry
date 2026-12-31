namespace Brindle.Web.Pages;

public partial class DashboardPage :
    IDisposable
{
    static readonly Feature[] totalFeatures =
    [
        Features.Aggregates,
        Features.Batching,
        Features.RowPolicies,
        Features.Masks
    ];

    static readonly Feature[] regionFeatures =
    [
        Features.Views,
        Features.Batching,
        Features.RowPolicies,
        Features.LiveQueries
    ];

    static readonly Feature[] lossFeatures =
    [
        Features.Grouping,
        Features.Batching,
        Features.RowPolicies,
        Features.Masks
    ];

    static readonly Feature[] paymentFeatures =
    [
        Features.Grouping,
        Features.Batching,
        Features.RowPolicies
    ];

    static readonly Feature[] catastropheFeatures =
    [
        Features.PocoSources,
        Features.Grouping,
        Features.Batching,
        Features.Caching
    ];

    static readonly Feature[] latestFeatures =
    [
        Features.SetOperations,
        Features.Functions,
        Features.Batching,
        Features.RowPolicies,
        Features.LiveQueries
    ];

    // How wide a bar is drawn at its longest, in pixels. A bar's length is an attribute of the
    // drawing and not a style, which is what lets it through the page's content policy.
    const int barWidth = 140;

    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    [Inject]
    public required ReferenceData Reference { get; set; }

    [Inject]
    public required LiveDesk Live { get; set; }

    IDisposable? workload;
    IDisposable? latest;
    Dashboard? dashboard;
    IReadOnlyList<RegionRow> regions = [];
    string? error;
    bool disposed;

    bool Staff => Session.Current?.IsStaff == true;

    // begin-snippet: brindleDashboardPage
    protected override async Task OnInitializedAsync()
    {
        // The dashboard is the desk's. A repair firm or a customer who finds their way here is not
        // asked on behalf of: the server would answer them with their own few rows, which is no
        // dashboard, so the page says what it is for instead.
        if (!Staff)
        {
            return;
        }

        try
        {
            // The moment a promise is late by is this screen's, and goes with the request.
            dashboard = await Client.ReadDashboard(Query, Clock.GetUtcNow());

            // The feed names a region by its code. The names are reference data, which came with
            // the sign-in, so this asks nothing.
            regions = await Reference.Regions();
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
        {
            error = Format.Failure(exception);
            return;
        }

        if (disposed)
        {
            // Left before it was answered. Nobody would be left to let go of what it held open.
            return;
        }

        // Two of the ten queries, held open: the same named queries the batch asked, ended in Live.
        // The view names no table a change could be matched to, so the server runs it again on any
        // change and sends it only where its answer moved.
        workload = Live.Watch(Live.Query.WorkloadNow(), _ => Moved(_, dashboard?.Regions));
        latest = Live.Watch(Live.Query.LatestNow(), _ => Moved(DashboardQueries.Feed(_), dashboard?.Latest));
    }
    // end-snippet

    // begin-snippet: brindleLiveDashboard
    // Told what the page already shows: nothing to do. Told anything else: every figure on the
    // page is the same claims counted another way, so all ten are asked again, as the one batch.
    Task Moved<T>(IReadOnlyList<T> now, IReadOnlyList<T>? shown) =>
        InvokeAsync(
            async () =>
            {
                if (shown is null ||
                    shown.SequenceEqual(now))
                {
                    return;
                }

                try
                {
                    dashboard = await Client.ReadDashboard(Query, Clock.GetUtcNow());
                    StateHasChanged();
                }
                catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
                {
                    // What is on screen stays, and the next change asks again.
                }
            });
    // end-snippet

    public void Dispose()
    {
        disposed = true;
        workload?.Dispose();
        latest?.Dispose();
    }

    /// <summary>How long a bar is, for a value against the largest it is drawn beside.</summary>
    static string Bar(decimal value, decimal most) =>
        most <= 0
            ? "0"
            : Math.Round(value / most * barWidth, 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>How many open claims of a catastrophe's kind its region has.</summary>
    int Exposed(Catastrophe catastrophe) =>
        dashboard!
            .Exposures
            .Where(_ => _.Region == catastrophe.Region && _.Loss == catastrophe.Loss)
            .Sum(_ => _.Claims);

    /// <summary>A region's name, from its code. The code itself where no such region is known.</summary>
    string Named(string code) =>
        regions.FirstOrDefault(_ => _.Code == code)?.Name ?? code;

    static string Claims(int count) =>
        count == 1 ? "1 open claim" : $"{count} open claims";
}
