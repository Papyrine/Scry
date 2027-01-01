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

    // The photo being looked at, the file being fetched, and what went wrong with the last one.
    Shown? shown;
    int? opening;
    string? fileError;

    // What is being sent from this page, and the one form that is open in it.
    readonly Sending sending = new();
    string? form;
    IReadOnlyList<AdjusterRow> adjusters = [];
    int adjuster;
    decimal? amount;
    string payee = "";
    string reason = "";
    string noteText = "";
    bool privileged;

    // What was typed into the last thing sent, while its answer is still to come and nothing else
    // has been started since.
    Typed? waiting;

    // Where the focus may go once the page is next drawn, if what had it is then gone, and whether
    // what is drawn is an answer, which may have a field to put right.
    string[] next = [];
    bool answered;

    string Kind => Session.Current?.Kind ?? "";

    bool Staff => Session.Current?.IsStaff == true;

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

    int People => file is null ? 0 : file.ThirdParties.Count + file.Witnesses.Count + file.Claimants.Count;

    bool Asked(ClaimParts part) => Parts.HasFlag(part);

    // begin-snippet: brindleClaimPage
    protected override async Task OnParametersSetAsync()
    {
        loaded = false;
        file = null;
        shown = null;
        fileError = null;
        form = null;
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
        if (!loaded ||
            next.Length == 0)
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

        await Script.Recover(places);
    }

    public void Dispose()
    {
        disposed = true;
        Client.CapabilitiesChanged -= Allowed;
        watching?.Dispose();
    }

    // A command is offered where this caller may ever send it. Whether they may send it against
    // this claim is the row's to say, and turns the button on or off. While the desk is frozen the
    // server refuses everything for one reason, so nothing is hidden and everything says why.
    bool Offered(string command) =>
        Client.Can(command) || Client.ReadOnly is not null;

    bool AnyOffered =>
        Offered(nameof(AssignClaim)) ||
        Offered(nameof(SetReserve)) ||
        Offered(nameof(ProposePayment)) ||
        Offered(nameof(ScreenClaim)) ||
        Offered(nameof(WithdrawClaim)) ||
        Offered(nameof(ReopenClaim));

    // The column is there only while a payment on the file is waiting for one of them: an empty
    // column costs the table the width its paid date needs.
    bool PaymentActions =>
        file is not null &&
        (Offered(nameof(ApprovePayment)) && file.Payments.Any(_ => _.Status == PaymentStatus.Proposed) ||
         Offered(nameof(IssuePayment)) && file.Payments.Any(_ => _.Status == PaymentStatus.Approved));

    bool Busy => sending.Busy is not null;

    // What a form's button is marked with while something is being sent. It keeps the focus, which
    // one that was disabled would lose, and what it sends is not sent twice.
    string? Waits => Busy ? "true" : null;

    string? NoteError => sending.For(nameof(AddNote.Text));

    async Task Show(string which)
    {
        waiting = null;
        sending.Clear();
        amount = null;
        payee = file?.Customer?.Name ?? "";
        reason = "";
        form = form == which ? null : which;
        if (form == "assign" &&
            adjusters.Count == 0)
        {
            adjusters = await Query.ReadAdjusters();
            adjuster = adjusters.FirstOrDefault(_ => _.Region == file?.Claim.Region)?.Id ?? 0;
        }
    }

    // begin-snippet: brindleSendFromPage
    // Every button and form on the page ends here. Done: the form closes and the page reads
    // itself again, so everything on it is what the server now says. Accepted and under way:
    // the same, once the work ends. Refused: the reason is shown where the person is looking.
    async Task Do(string name, Func<Task<ScryCommandOutcome>> send, string? pending = null)
    {
        if (Busy)
        {
            return;
        }

        var claim = Id;
        var typed = new Typed(form, adjuster, amount, payee, reason, noteText, privileged);
        waiting = null;
        writing = true;
        try
        {
            if (await sending.Send(name, send, pending) is not { } outcome)
            {
                return;
            }

            form = null;
            noteText = "";
            privileged = false;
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
            next = [$"[data-testid='do-{name}']", "[data-testid='payment-actions'] button", "[data-testid='payments'] h2"];
        }
    }

    async Task Follow(ScryCommandOutcome outcome, Typed typed, int claim)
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
            }
        }

        // Still this claim's page: read it again, with what the worker did.
        await Read();
        await InvokeAsync(StateHasChanged);
    }

    // A server slower than the client waits says no after the form has closed. It opens again as it
    // was sent, for what was wrong to be shown in it. A note begun since is kept.
    void PutBack(Typed typed)
    {
        form = typed.Form;
        adjuster = typed.Adjuster;
        amount = typed.Amount;
        payee = typed.Payee;
        reason = typed.Reason;
        if (noteText.Length == 0)
        {
            noteText = typed.Note;
            privileged = typed.Privileged;
        }
    }

    sealed record Typed(string? Form, int Adjuster, decimal? Amount, string Payee, string Reason, string Note, bool Privileged);
    // end-snippet

    Task Assign() =>
        Do("assign", () => Query.Commands.AssignClaim(new() {Id = Id, AdjusterId = adjuster}));

    Task Reserve() =>
        Do("reserve", () => Query.Commands.SetReserve(new() {ClaimId = Id, Amount = amount ?? 0}));

    Task Propose() =>
        Do("propose", async () => await Query.Commands.ProposePayment(new() {ClaimId = Id, Amount = amount ?? 0, Payee = payee}));

    Task Withdraw() =>
        Do("withdraw", () => Query.Commands.WithdrawClaim(new() {Id = Id, Reason = reason}));

    Task Reopen() =>
        Do("reopen", () => Query.Commands.ReopenClaim(new() {Id = Id}));

    Task Screen() =>
        Do(
            "screen",
            () => Query.Commands.ScreenClaim(new() {Id = Id}),
            "Screening is running. It is listed under Work until it is done, and the score will appear here.");

    Task Note() =>
        Do("note", () => Query.Commands.AddNote(new() {ClaimId = Id, Text = noteText, Privileged = privileged}));

    Task Approve(PaymentRow payment) =>
        Do($"approve-{payment.Id}", () => Query.Commands.ApprovePayment(new() {Id = payment.Id}));

    Task Issue(PaymentRow payment) =>
        Do(
            $"issue-{payment.Id}",
            () => Query.Commands.IssuePayment(new() {Id = payment.Id}),
            $"{Format.Money(payment.Amount)} is on its way to the bank. It is listed under Work until it is paid.");

    // begin-snippet: brindleOpenDocument
    // The list said what the file is and carried a handle to it. This is the first time its bytes
    // are asked for, by this row's key, and the server decides again whether this caller is handed
    // them: the handle is no permission, and the answer may have changed since the list was read.
    async Task Open(DocumentRow document)
    {
        if (opening is not null)
        {
            return;
        }

        opening = document.Id;
        fileError = null;
        try
        {
            await using var stream = await document.File.OpenAsync();
            if (stream is null)
            {
                fileError = $"{document.FileName} has nothing in it.";
                return;
            }

            var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            var bytes = buffer.ToArray();
            if (document.Kind == DocumentKind.Photo)
            {
                shown = new(document, bytes);
            }
            else
            {
                await Save(document, bytes);
            }
        }
        catch (ScryRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // Refused, removed and never there are one answer, so the page cannot say which.
            fileError = $"{document.FileName} is not available to you.";
        }
        finally
        {
            opening = null;
        }
    }
    // end-snippet

    async Task Save(DocumentRow document, byte[] bytes)
    {
        using var reference = new DotNetStreamReference(new MemoryStream(bytes));
        try
        {
            await Script.InvokeVoidAsync("brindle.save", document.FileName, document.ContentType, reference);
        }
        catch (JSException)
        {
            fileError = $"{document.FileName} could not be saved.";
        }
    }

    void Close()
    {
        next = [$"#{FileId(shown!.Document)}"];
        shown = null;
    }

    static string FileId(DocumentRow document) =>
        $"file-{document.Id.ToString(CultureInfo.InvariantCulture)}";

    // A picture small enough to be written into the page. The content policy allows an image from
    // a data address and nothing else from one.
    static string Picture(string contentType, byte[] bytes) =>
        $"data:{contentType};base64,{Convert.ToBase64String(bytes)}";

    sealed record Shown(DocumentRow Document, byte[] Bytes);

    static string Band(int score) =>
        score switch
        {
            >= 70 => "high",
            >= 30 => "middling",
            _ => "low"
        };
}
