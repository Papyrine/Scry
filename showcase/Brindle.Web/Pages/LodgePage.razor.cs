namespace Brindle.Web.Pages;

public partial class LodgePage
{
    static readonly Feature[] formFeatures =
    [
        Features.Commands,
        Features.Validation,
        Features.CommandReasons,
        Features.Transactions,
        Features.Caching
    ];

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required ReferenceData Reference { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    readonly Sending sending = new();
    readonly List<Line> lines = [new()];
    IReadOnlyList<RegionRow> regions = [];
    string policy = "";
    int region;
    LossType loss;
    DateOnly lossDate;
    string summary = "";

    protected override async Task OnInitializedAsync()
    {
        lossDate = DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime);

        // Held since sign-in, so this asks the server nothing.
        regions = await Reference.Regions();
        region = Session.Current?.RegionId ?? (regions.Count > 0 ? regions[0].Id : 0);
    }

    // begin-snippet: brindleLodgePage
    async Task Lodge()
    {
        // Sent as typed. Nothing is checked here first: the server is the one place the rules are,
        // and it answers with every problem at once, each against its field.
        var command = new LodgeClaim
        {
            PolicyNumber = policy.Trim(),
            RegionId = region,
            LossType = loss,
            LossDate = lossDate,
            Summary = summary.Trim(),
            Items = [.. lines.Select(_ => _.Item)],
            Amounts = [.. lines.Select(_ => _.Amount ?? 0)],

            // This form is the desk's, and the desk takes claims by phone.
            Channel = Channel.Phone
        };

        ScryCommandOutcome<ClaimLodged>? lodged = null;
        var outcome = await sending.Send("lodge", async () => lodged = await Query.Commands.LodgeClaim(command));
        if (outcome is not null &&
            lodged is {Status: ScryCommandStatus.Completed})
        {
            // The handler's answer: the claim it opened, to go straight to.
            Navigation.NavigateTo(Session.Link($"claims/{lodged.Value.Id}"));
        }
    }
    // end-snippet

    sealed class Line
    {
        public string Item { get; set; } = "";

        public decimal? Amount { get; set; }
    }
}
