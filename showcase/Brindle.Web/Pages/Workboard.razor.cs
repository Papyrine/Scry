namespace Brindle.Web.Pages;

public partial class Workboard
{
    static readonly Feature[] features =
    [
        Features.TypedQueries,
        Features.Projections,
        Features.RowPolicies,
        Features.Masks,
        Features.QueryFilters
    ];

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    IReadOnlyList<WorkboardRow>? rows;
    string? error;
    DateTimeOffset now;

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
            _ => "Open claims, soonest promise first."
        };

    // What was claimed is masked from a repair firm, on every row. A column of nothing is not worth
    // its width, so a firm's list has none. The server is what keeps the figure back.
    bool ShowsClaimed => Session.Current?.Kind != "Supplier";

    // begin-snippet: brindleWorkboardPage
    protected override async Task OnInitializedAsync()
    {
        now = Clock.GetUtcNow();
        try
        {
            rows = await Query
                .OpenClaims()
                .Take(100)
                .ToListAsync();
        }
        catch (ScryRequestException exception)
        {
            error = exception.Message;
        }
    }
    // end-snippet
}
