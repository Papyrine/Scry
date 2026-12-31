namespace Brindle.Web.Pages;

public partial class LodgePage :
    IDisposable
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

    // Whether a claim has been sent and not yet answered, however long that takes: a second press
    // would open a second claim.
    bool lodging;
    bool disposed;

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

        lodging = true;
        try
        {
            ScryCommandOutcome<ClaimLodged>? lodged = null;
            if (await sending.Send("lodge", async () => lodged = await Query.Commands.LodgeClaim(command)) is null ||
                lodged is null)
            {
                return;
            }

            // Slow, it is listed under Work, and the form stays as it was sent until the answer
            // comes. The answer is dealt with the same either way.
            var ended = await lodged.Completion;
            if (sending.Ended(ended) &&
                !disposed)
            {
                // The handler's answer: the claim it opened, to go straight to.
                Navigation.NavigateTo(Session.Link($"claims/{ended.Value.Id}"));
            }
        }
        finally
        {
            lodging = false;
        }
    }
    // end-snippet

    public void Dispose() =>
        disposed = true;

    sealed class Line
    {
        public string Item { get; set; } = "";

        public decimal? Amount { get; set; }
    }
}
