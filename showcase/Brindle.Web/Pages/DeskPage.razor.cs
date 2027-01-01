namespace Brindle.Web.Pages;

public partial class DeskPage :
    IDisposable
{
    static readonly Feature[] freezeFeatures =
    [
        Features.ReadOnly,
        Features.Commands,
        Features.CommandReasons
    ];

    static readonly Feature[] moveFeatures =
    [
        Features.CarriedCommands,
        Features.Mailbox,
        Features.Validation,
        Features.TypedQueries
    ];

    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required IJSRuntime Script { get; set; }

    readonly Sending freezing = new();
    readonly Sending moving = new();
    IReadOnlyList<AdjusterRow> adjusters = [];
    string reason = "";
    int from;
    int to;
    string? moved;

    // Whether something has been sent and answered since the page was last drawn: a field may be
    // wrong, and freezing the desk swaps the button that was pressed for the one that ends it.
    bool sent;

    bool Busy => freezing.Busy is not null || moving.Busy is not null;

    protected override async Task OnInitializedAsync()
    {
        Client.CapabilitiesChanged += Changed;
        using (Purpose.Of("Move claims"))
        {
            adjusters = await Query.Adjusters().ToListAsync();
        }

        from = adjusters.Count > 0 ? adjusters[0].Id : 0;
        to = adjusters.Count > 1 ? adjusters[1].Id : 0;
    }

    // begin-snippet: brindleFreezePage
    async Task StartFreeze()
    {
        if (await freezing.Send("freeze", () => Query.Commands.StartFreeze(new() {Reason = reason.Trim()})) is not null)
        {
            // What every caller may do has just changed. This client asks again, and everything
            // bound to it, here and in the layout, is drawn again when the answer arrives.
            await Client.RefreshCapabilitiesAsync();
        }

        sent = true;
    }

    async Task EndFreeze()
    {
        if (await freezing.Send("thaw", () => Query.Commands.EndFreeze(new())) is not null)
        {
            reason = "";
            await Client.RefreshCapabilitiesAsync();
        }

        sent = true;
    }
    // end-snippet

    // begin-snippet: brindleReassignPage
    async Task Reassign()
    {
        moved = null;
        ScryCommandOutcome<ClaimsReassigned>? answer = null;
        var command = new ReassignClaims
        {
            FromAdjusterId = from,
            ToAdjusterId = to
        };
        if (await moving.Send("move", async () => answer = await Query.Commands.ReassignClaims(command)) is null ||
            answer is null)
        {
            sent = true;
            return;
        }

        // Done by the worker. Quick, it is done before the client stops waiting; slow, the page is
        // told it is under way and this carries on when it ends. The result is the same either way.
        var ended = await answer.Completion;
        moving.Clear();
        moved = ended.Status == ScryCommandStatus.Completed
            ? Counted(ended.Value.Count)
            : ended.Error ?? "They could not be moved.";
    }
    // end-snippet

    static string Counted(int count) =>
        count switch
        {
            0 => "There were no open claims to move.",
            1 => "1 claim moved.",
            _ => $"{count} claims moved."
        };

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!sent)
        {
            return;
        }

        sent = false;
        await Script.Correct();
        await Script.Recover("[data-testid='end-freeze']", "[data-testid='start-freeze']");
    }

    void Changed() =>
        _ = InvokeAsync(StateHasChanged);

    public void Dispose() =>
        Client.CapabilitiesChanged -= Changed;
}
