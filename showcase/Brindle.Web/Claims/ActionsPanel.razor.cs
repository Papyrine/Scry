namespace Brindle.Web.Claims;

public partial class ActionsPanel
{
    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Parameter, EditorRequired]
    public int ClaimId { get; set; }

    /// <summary>What this caller may do to this claim, as its row said.</summary>
    [Parameter, EditorRequired]
    public required ClaimActions May { get; set; }

    [Parameter, EditorRequired]
    public required Draft Draft { get; set; }

    [Parameter, EditorRequired]
    public required Sending Sending { get; set; }

    /// <summary>Who a claim can be given to. Read when that form is first opened.</summary>
    [Parameter, EditorRequired]
    public required IReadOnlyList<AdjusterRow> Adjusters { get; set; }

    /// <summary>Opens a form by name, or closes it where it is the one that is open.</summary>
    [Parameter, EditorRequired]
    public EventCallback<string> OnOpen { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<ClaimCommand> OnSend { get; set; }

    bool Busy => Sending.Busy is not null;

    Task Assign() =>
        OnSend.InvokeAsync(
            new("assign", () => Query.Commands.AssignClaim(new() {Id = ClaimId, AdjusterId = Draft.Adjuster})));

    Task Reserve() =>
        OnSend.InvokeAsync(
            new("reserve", () => Query.Commands.SetReserve(new() {ClaimId = ClaimId, Amount = Draft.Amount ?? 0})));

    Task Propose() =>
        OnSend.InvokeAsync(
            new("propose", async () => await Query.Commands.ProposePayment(new() {ClaimId = ClaimId, Amount = Draft.Amount ?? 0, Payee = Draft.Payee})));

    Task Withdraw() =>
        OnSend.InvokeAsync(
            new("withdraw", () => Query.Commands.WithdrawClaim(new() {Id = ClaimId, Reason = Draft.Reason})));

    Task Reopen() =>
        OnSend.InvokeAsync(
            new("reopen", () => Query.Commands.ReopenClaim(new() {Id = ClaimId})));

    Task Screen() =>
        OnSend.InvokeAsync(
            new(
                "screen",
                () => Query.Commands.ScreenClaim(new() {Id = ClaimId}),
                "Screening is running. It is listed under Work until it is done, and the score will appear here."));
}
