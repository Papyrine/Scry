namespace Brindle.Web.Pages;

public partial class ClaimPage :
    IDisposable
{
    static readonly Feature[] claimFeatures =
    [
        Features.TypedQueries,
        Features.Projections,
        Features.RowPolicies,
        Features.Masks,
        Features.Batching,
        Features.Caching,
        Features.QueryFilters,
        Features.LiveQueries,
        Features.ChangeSignals,
        Features.SignalR
    ];

    static readonly Feature[] customerFeatures =
    [
        Features.Batching,
        Features.Joins,
        Features.RowPolicies,
        Features.Masks,
        Features.DisclosureAudit
    ];

    static readonly Feature[] partFeatures =
    [
        Features.Batching,
        Features.RowPolicies
    ];

    static readonly Feature[] documentFeatures =
    [
        Features.Batching,
        Features.RowPolicies,
        Features.BinaryTransfer,
        Features.Attachments
    ];

    static readonly Feature[] peopleFeatures =
    [
        Features.Batching,
        Features.DerivedTypes,
        Features.RowPolicies
    ];

    static readonly Feature[] actionFeatures =
    [
        Features.CommandCapabilities,
        Features.Commands,
        Features.CommandReasons,
        Features.Validation,
        Features.CarriedCommands,
        Features.ReadOnly
    ];

    [Parameter]
    public int Id { get; set; }

    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    [Inject]
    public required IJSRuntime Script { get; set; }

    [Inject]
    public required LiveDesk Live { get; set; }

    // The claim held open: what its file came to when last heard of.
    IDisposable? watching;
    ClaimPulse? pulse;
    bool heard;

    // Whether this page is part way through sending something and reading what came of it.
    bool writing;

    // What the file on screen comes to, where the page asked for every part of it.
    ClaimPulse? OnScreen =>
        file is null || Parts != ClaimParts.All
            ? null
            : new(
                file.Claim.Status,
                file.Claim.Reserve,
                file.Claim.Adjuster,
                file.Notes.Count,
                file.Payments.Count,
                file.Payments.Count(_ => _.Status == PaymentStatus.Proposed),
                file.Payments.Count(_ => _.Status == PaymentStatus.Approved),
                file.Payments.Count(_ => _.Status == PaymentStatus.Issued),
                file.Jobs.Count);

    ClaimFile? file;
    bool loaded;
    string? error;
    DateTimeOffset now;

    // The photo being looked at.
    ShownFile? shown;

    // What is being sent from this page, and what is typed into its forms.
    readonly Sending sending = new();
    Draft draft = new();
    IReadOnlyList<AdjusterRow> adjusters = [];

    // What was typed into the last thing sent, while its answer is still to come and nothing else
    // has been started since.
    Draft? waiting;

    // Where the focus may go once the page is next drawn, if what had it is then gone, and whether
    // what is drawn is an answer, which may have a field to put right.
    string[] next = [];
    bool answered;

    string Kind => Session.Current?.Kind ?? "";

    string Title => file?.Claim.Number ?? "Claim";

    string Back =>
        Kind switch
        {
            "Supplier" => "Your jobs",
            "Policyholder" => "Your claims",
            _ => "Workboard"
        };

    // begin-snippet: brindleClaimParts
    // What this caller's page has room for. It decides what is asked, and nothing about what is
    // answered: a customer who asked for the notes would be sent none.
    ClaimParts Parts =>
        Kind switch
        {
            "Supplier" => ClaimParts.Documents | ClaimParts.Jobs,
            "Policyholder" => ClaimParts.Documents | ClaimParts.Payments | ClaimParts.Jobs | ClaimParts.Identity,
            _ => ClaimParts.All
        };
    // end-snippet

    bool Asked(ClaimParts part) => Parts.HasFlag(part);

    // begin-snippet: brindleClaimPage
    protected override async Task OnParametersSetAsync()
    {
        loaded = false;
        file = null;
        shown = null;
        draft.Form = null;
        waiting = null;
        sending.Clear();
        await Read();
        loaded = true;

        // The link that led here went with the page it was on. What was opened is read out first.
        next = ["h1"];
        Watch();
    }

    async Task Read()
    {
        now = Clock.GetUtcNow();
        error = null;
        frozen = Client.ReadOnly ?? frozen;
        try
        {
            // The whole page, in one round trip. A caller who may read the archive asks past the
            // filter that hides an archived claim, so a link to one opens it.
            file = await Client.ReadClaimFile(Query, Id, Parts, Query.Commands.CanReadArchive);
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
        {
            error = Format.Failure(exception);
        }
    }
    // end-snippet

    // begin-snippet: brindleLiveClaimPage
    // The page is read once, as a batch, and a live query is not asked to carry it all again each
    // time a note is added. What is held open is a row of counts: small, and enough to say that
    // the file is no longer what is on screen. The page then reads its batch again.
    void Watch()
    {
        watching?.Dispose();
        watching = null;
        pulse = null;
        heard = false;

        // Nothing to hold open for a claim that was not found, nor for a page left before it was
        // answered: nobody would be left to let go of it.
        if (disposed ||
            file is null)
        {
            return;
        }

        var claim = Id;
        watching = Live.Watch(
            Live.Query.ClaimNow(claim),
            now => InvokeAsync(
                async () =>
                {
                    var first = !heard;
                    var before = pulse;
                    heard = true;
                    pulse = now;

                    // What this page wrote itself it reads itself, and is then told of. So the
                    // telling waits for the reading, and is then nothing new.
                    while (writing)
                    {
                        await Task.Delay(25);
                    }

                    if (before == now ||
                        now == OnScreen ||
                        claim != Id)
                    {
                        return;
                    }

                    // The first answer is nearly always the file as it was just read, and is then
                    // what is on screen. Where it is not, something was written between the page
                    // reading and this query being held, and nothing else will ever say so. A page
                    // showing part of the file has nothing to compare with, and takes it as read.
                    if (first &&
                        OnScreen is null)
                    {
                        return;
                    }

                    await Read();
                    StateHasChanged();
                }));
    }
    // end-snippet

    // What this caller may do has been asked again, which is what the freeze starting or ending
    // under an open page comes to. Whether each button is on is the claim's row to say, so the
    // page reads its batch again, until the row has heard of the freeze too: the node that answers
    // the batch need not be the one that said what this caller may do.
    protected override void OnInitialized() =>
        Client.CapabilitiesChanged += Allowed;

    void Allowed() =>
        _ = InvokeAsync(
            () =>
            {
                var claim = Id;
                return Settling.Until(
                    async () =>
                    {
                        if (disposed ||
                            file is null ||
                            writing ||
                            claim != Id)
                        {
                            return true;
                        }

                        await Read();
                        StateHasChanged();
                        return FreezeAgrees;
                    });
            });

    // Whether the claim's row and the banner say the same of the freeze. While it is on, it is the
    // reason every gated command is refused for, a reserve among them; once it is over, no row
    // still gives it.
    bool FreezeAgrees =>
        file?.Actions is not { } may ||
        (Client.ReadOnly is { } refusal
            ? may.WhyNotReserve == refusal
            : frozen is null || may.WhyNotReserve != frozen);

    // Why the desk was last frozen while this page was open.
    string? frozen;
    bool disposed;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!loaded)
        {
            return;
        }

        var places = next;
        next = [];
        if (answered)
        {
            answered = false;
            await Script.Correct();
        }

        if (places.Length > 0)
        {
            await Script.Recover(places);
        }
    }

    public void Dispose()
    {
        disposed = true;
        Client.CapabilitiesChanged -= Allowed;
        watching?.Dispose();
    }

    bool AnyOffered =>
        Client.Offered(nameof(AssignClaim)) ||
        Client.Offered(nameof(SetReserve)) ||
        Client.Offered(nameof(ProposePayment)) ||
        Client.Offered(nameof(ScreenClaim)) ||
        Client.Offered(nameof(WithdrawClaim)) ||
        Client.Offered(nameof(ReopenClaim));

    async Task Show(string which)
    {
        waiting = null;
        sending.Clear();
        draft.Amount = null;
        draft.Payee = file?.Customer?.Name ?? "";
        draft.Reason = "";
        draft.Form = draft.Form == which ? null : which;
        if (draft.Form == "assign" &&
            adjusters.Count == 0)
        {
            adjusters = await Query.ReadAdjusters();
            draft.Adjuster = adjusters.FirstOrDefault(_ => _.Region == file?.Claim.Region)?.Id ?? 0;
        }
    }

    // begin-snippet: brindleSendFromPage
    // Every button and form on the page ends here, whichever panel it is in. Done: the form closes
    // and the page reads itself again, so everything on it is what the server now says. Accepted
    // and under way: the same, once the work ends. Refused: the reason is shown where the person
    // is looking.
    async Task Do(ClaimCommand command)
    {
        if (sending.Busy is not null)
        {
            return;
        }

        var claim = Id;
        var typed = draft with {};
        waiting = null;
        writing = true;
        try
        {
            if (await sending.Send(command.Name, command.Send, command.Pending) is not { } outcome)
            {
                return;
            }

            draft.Form = null;
            draft.Note = "";
            draft.Privileged = false;
            if (outcome.Status == ScryCommandStatus.Pending)
            {
                waiting = typed;
                _ = Follow(outcome, typed, claim);
                return;
            }

            await Read();
        }
        finally
        {
            writing = false;

            answered = true;

            // The button that opened the form, or what is left of the payment's row.
            next = [$"[data-testid='do-{command.Name}']", "[data-testid='payment-actions'] button", "[data-testid='payments'] h2"];
        }
    }

    async Task Follow(ScryCommandOutcome outcome, Draft typed, int claim)
    {
        var ended = await outcome.Completion;
        if (disposed ||
            claim != Id)
        {
            return;
        }

        // Shown as it would have been at once, unless the person has gone on to something else: that
        // is left alone, and Work says how this ended. By reference, since two buttons pressed one
        // after the other hold the same nothing.
        if (ReferenceEquals(waiting, typed))
        {
            waiting = null;
            if (!sending.Ended(ended))
            {
                PutBack(typed);
                answered = true;
            }
        }

        // Still this claim's page: read it again, with what the worker did.
        await Read();
        await InvokeAsync(StateHasChanged);
    }

    // A server slower than the client waits says no after the form has closed. It opens again as it
    // was sent, for what was wrong to be shown in it. A note begun since is kept.
    void PutBack(Draft typed)
    {
        if (draft.Note.Length > 0)
        {
            typed.Note = draft.Note;
            typed.Privileged = draft.Privileged;
        }

        draft = typed;
    }
    // end-snippet
}
