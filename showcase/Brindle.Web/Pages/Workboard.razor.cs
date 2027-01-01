namespace Brindle.Web.Pages;

public partial class Workboard :
    IDisposable
{
    static readonly Feature[] features =
    [
        Features.TypedQueries,
        Features.Projections,
        Features.Functions,
        Features.KeysetPaging,
        Features.Batching,
        Features.RowPolicies,
        Features.Masks,
        Features.QueryFilters,
        Features.Capabilities,
        Features.Caching,
        Features.LiveQueries,
        Features.ChangeSignals
    ];

    static readonly Stage[] stages = [Stage.Open, Stage.Closed, Stage.All];

    static readonly Stage[] stagesWithArchive = [.. stages, Stage.Archived];

    static readonly LossType[] losses = Enum.GetValues<LossType>();

    // How the list tells one row from another as rows arrive around the ones it holds: two readings
    // of a claim are the same row.
    static readonly IEqualityComparer<WorkboardRow> sameClaim =
        EqualityComparer<WorkboardRow>.Create((left, right) => left?.Id == right?.Id, _ => _.Id);

    // How long the search waits after a key before it asks, so that a word is one question.
    static readonly TimeSpan pause = TimeSpan.FromMilliseconds(250);

    // The height of a row, in pixels. The list works out from it how many rows are in view, and the
    // stylesheet holds every row of the board to it.
    const float rowHeight = 49;

    // How many rows the list keeps drawn beyond each edge of what is in view. Enough that a turn of
    // the wheel lands on rows already there, and few enough that a screen of rows and these on
    // both sides of it are still within the first page.
    const int overscan = 5;

    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required BoardState Board { get; set; }

    [Inject]
    public required ReferenceData Reference { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    [Inject]
    public required LiveDesk Live { get; set; }

    // The top of the board as filtered, held open, and whether it has moved under a board that
    // has been read too far down to be swapped for a new one unasked.
    IDisposable? watching;
    bool moved;

    /// <summary>How many claims the board asks for at a time.</summary>
    [Parameter]
    public int PageSize { get; set; } = WorkboardQueries.PageSize;

    Listing? listing;
    IReadOnlyList<RegionRow> regions = [];
    string? error;
    DateTimeOffset now;
    int asked;
    CancelSource? typing;

    bool Staff => Session.Current?.IsStaff == true;

    // The archive is offered to a caller the server says may read it. That is advice to the page,
    // and the server decides again on every query that asks to read past the filter.
    Stage[] Stages => Query.Commands.CanReadArchive ? stagesWithArchive : stages;

    // The page asks one question whoever is signed in. What differs is the answer, and so the name.
    string Heading =>
        Session.Current?.Kind switch
        {
            "Supplier" => "Your jobs",
            "Policyholder" => "Your claims",
            _ => "Workboard"
        };

    string Sub =>
        Session.Current?.Kind switch
        {
            "Supplier" => "The claims Brindle has sent you work on.",
            "Policyholder" => "What you have claimed for, and where each claim has got to.",
            _ => "Claims by promise, soonest first."
        };

    // A customer's claims are all their own, so theirs is not a name worth searching by.
    string Hint =>
        Session.Current?.Kind == "Policyholder"
            ? "Claim number or what happened"
            : "Claim number, what happened, or customer";

    // What was claimed is masked from a repair firm, on every row. A column of nothing is not worth
    // its width, so a firm's list has none. The server is what keeps the figure back.
    bool ShowsClaimed => Session.Current?.Kind != "Supplier";

    int Columns => ShowsClaimed ? 8 : 7;

    string Count =>
        listing!.Filter.Stage switch
        {
            Stage.Open => $"{listing.Total} open",
            Stage.Closed => $"{listing.Total} closed",
            Stage.Archived => $"{listing.Total} archived",
            _ => listing.Total == 1 ? "1 claim" : $"{listing.Total} claims"
        };

    string Said =>
        listing switch
        {
            null => "",
            _ when moved => "The board has changed since it was read.",
            {Rows.Count: 0} => Nothing,
            _ => $"Claims: {Count}."
        };

    string Nothing =>
        listing!.Filter == new BoardFilter()
            ? "Nothing open. Every claim you can see is closed."
            : "No claim matches.";

    protected override async Task OnInitializedAsync()
    {
        now = Clock.GetUtcNow();

        // Reference data, which came with the sign-in: nothing is asked here. Only someone who
        // reads more than one region has a use for choosing one.
        if (Session.Current is {IsStaff: true, Role: not "Adjuster"})
        {
            regions = await Reference.Regions();
        }

        // As it was left: coming back from a claim finds the board where it was.
        await Show(Board.Filter);
    }

    // begin-snippet: brindleWorkboardPage
    async Task Show(BoardFilter filter, bool restarted = false)
    {
        Board.Filter = filter;
        var mine = ++asked;
        try
        {
            var start = await Client.StartBoard(Query, filter, PageSize);

            // Answers come back in whatever order the network likes. Only the last one asked for is shown.
            if (mine == asked)
            {
                listing = new(filter, start, restarted);
                error = null;
                moved = false;
                Watch(filter);
            }
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
        {
            if (exception is ScryPermissionException)
            {
                // Refused for who is asking, on a board the page offered: what the page was told
                // this caller may do is out of date. Asked again, so the page stops offering it.
                await Client.RefreshCapabilitiesAsync();
            }

            if (mine == asked)
            {
                listing = null;
                error = Format.Failure(exception);
            }
        }
    }

    // What the list calls as it is scrolled: the rows from one index on. Rows already read are
    // handed back as they are. The rest are read from where the last page ended, since a cursor
    // only goes forward: a jump to the foot of a long board is read in a few long pages, and a
    // step past the last row in one short one.
    async ValueTask<ItemsProviderResult<WorkboardRow>> More(ItemsProviderRequest request)
    {
        if (listing is not { } board)
        {
            return new([], 0);
        }

        var cancel = request.CancellationToken;
        var wanted = request.StartIndex + request.Count;
        await board.Gate.WaitAsync(cancel);
        try
        {
            if (listing != board)
            {
                // Begun again, or narrowed, while this waited its turn. The rows are the new board's.
                return await More(request);
            }

            while (board.Rows.Count < wanted &&
                   board.Cursor is { } cursor)
            {
                // Given up on between pages and never during one. The list changes its mind as it opens
                // and as it is scrolled, and whatever it wants next starts with this same page: one
                // stopped part way would only be asked for again.
                cancel.ThrowIfCancellationRequested();
                var size = Math.Clamp(wanted - board.Rows.Count, PageSize, WorkboardQueries.LongestPage);
                board.Add(await Query.MoreOfBoard(board.Filter, cursor, size));
            }
        }
        catch (Exception exception) when (
            listing != board &&
            exception is ScryRequestException or ScryPermissionException)
        {
            // More of a board that is no longer the one on screen. What became of it is nobody's concern.
            return new([], 0);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The list has scrolled on and no longer wants these rows. It lets a cancellation pass
            // where it carries the list's own token, and an HTTP client may throw one that does not.
            throw new OperationCanceledException(cancel);
        }
        catch (ScryRequestException exception)
        {
            // A cursor the server will not take is a place lost, and nothing else: the rows are all
            // still there, so the board starts again from its top. Once. A second refusal is shown.
            if (exception.Code == ScryErrorCode.InvalidCursor &&
                !board.Restarted)
            {
                await Show(board.Filter, restarted: true);
            }
            else
            {
                listing = null;
                error = exception.Message;
            }

            StateHasChanged();
            return new([], 0);
        }
        catch (ScryPermissionException exception)
        {
            listing = null;
            error = Format.Failure(exception);
            StateHasChanged();
            return new([], 0);
        }
        finally
        {
            board.Gate.Release();
        }

        return new(board.Rows.Skip(request.StartIndex).Take(request.Count), board.Reach);
    }
    // end-snippet

    // begin-snippet: brindleLiveBoardPage
    // The board is read by cursor, a page at a time, which a live query is not. So what is held
    // open is its top, as filtered: when that is no longer the rows on screen, a board still on its
    // first page is read again where it stands, and one scrolled further says so and waits to be asked.
    void Watch(BoardFilter filter)
    {
        watching?.Dispose();
        watching = Live.Watch(
            Live.Query.BoardNow(filter),
            top => InvokeAsync(
                async () =>
                {
                    if (listing is not { } board ||
                        board.Filter != filter ||
                        board.Rows.Take(top.Count).SequenceEqual(top.Take(board.Rows.Count)))
                    {
                        return;
                    }

                    if (board.Rows.Count > PageSize)
                    {
                        moved = true;
                    }
                    else
                    {
                        await Show(filter);
                    }

                    StateHasChanged();
                }));
    }
    // end-snippet

    Task Staged(Stage stage) =>
        Show(Board.Filter with {Stage = stage});

    Task LossChosen(ChangeEventArgs change) =>
        Show(Board.Filter with {Loss = Enum.TryParse<LossType>(change.Value?.ToString(), out var loss) ? loss : null});

    Task RegionChosen(ChangeEventArgs change) =>
        Show(Board.Filter with {Region = int.TryParse(change.Value?.ToString(), CultureInfo.InvariantCulture, out var region) ? region : null});

    Task LateToggled(ChangeEventArgs change) =>
        Show(Board.Filter with {DueBefore = change.Value is true ? now : null});

    async Task Typed(ChangeEventArgs change)
    {
        Board.Filter = Board.Filter with {Text = change.Value?.ToString() ?? ""};

        typing?.Cancel();
        var mine = typing = new();
        try
        {
            await Task.Delay(pause, mine.Token);
        }
        catch (OperationCanceledException)
        {
            // Another key came first, and its wait is the one that counts.
            return;
        }

        await Show(Board.Filter);
    }

    public void Dispose()
    {
        typing?.Cancel();
        watching?.Dispose();

        // A board still on its way is then not the last one asked for, and is dropped when it comes:
        // shown, it would hold a query open that nobody is left to let go of. A page of rows is of a
        // board that is not on screen.
        asked++;
        listing = null;
    }

    /// <summary>One board as far as it has been read: every page so far, and where the next one starts.</summary>
    sealed class Listing(BoardFilter filter, BoardStart start, bool restarted)
    {
        public BoardFilter Filter => filter;

        /// <summary>How many claims the board has, as counted when it was first asked for.</summary>
        public int Total => start.Total;

        /// <summary>Whether this is a board begun again because the server refused its cursor.</summary>
        public bool Restarted => restarted;

        public List<WorkboardRow> Rows { get; } = [.. start.Page.Items];

        /// <summary>Where the next page starts. Null once the last page has been read.</summary>
        public string? Cursor { get; private set; } = Next(start.Page);

        /// <summary>Holds the list to one request at a time: each page starts where the last ended.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public void Add(ScryPage<WorkboardRow> page)
        {
            Rows.AddRange(page.Items);
            Cursor = Next(page);
        }

        /// <summary>
        /// How many rows the list is told there are, which is how long it draws its scrollbar: the
        /// count, until the board has been read to its end and the rows themselves say. The two
        /// differ where claims came or went since the count was taken, and a board with more
        /// after the count ran out always has room for one more row, which is what asks for it.
        /// </summary>
        public int Reach =>
            Cursor is null
                ? Rows.Count
                : Math.Max(Total, Rows.Count + 1);

        static string? Next(ScryPage<WorkboardRow> page) =>
            page.HasMore ? page.Cursor : null;
    }
}
