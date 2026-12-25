namespace Brindle.Web.Pages;

public partial class ClaimPage
{
    static readonly Feature[] claimFeatures =
    [
        Features.TypedQueries,
        Features.Projections,
        Features.RowPolicies,
        Features.Masks,
        Features.Batching,
        Features.QueryFilters
    ];

    static readonly Feature[] customerFeatures =
    [
        Features.Batching,
        Features.Joins,
        Features.RowPolicies,
        Features.Masks
    ];

    static readonly Feature[] partFeatures =
    [
        Features.Batching,
        Features.RowPolicies
    ];

    static readonly Feature[] peopleFeatures =
    [
        Features.Batching,
        Features.DerivedTypes,
        Features.RowPolicies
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

    ClaimFile? file;
    bool loaded;
    string? error;
    DateTimeOffset now;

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
            "Policyholder" => ClaimParts.Documents | ClaimParts.Payments | ClaimParts.Jobs,
            _ => ClaimParts.All
        };
    // end-snippet

    int People => file is null ? 0 : file.ThirdParties.Count + file.Witnesses.Count + file.Claimants.Count;

    bool Asked(ClaimParts part) => Parts.HasFlag(part);

    // begin-snippet: brindleClaimPage
    protected override async Task OnParametersSetAsync()
    {
        now = Clock.GetUtcNow();
        loaded = false;
        file = null;
        error = null;
        try
        {
            // The whole page, in one request. A caller who may read the archive asks past the
            // filter that hides an archived claim, so a link to one opens it.
            file = await Client.ReadClaimFile(Query, Id, Parts, Query.Commands.CanReadArchive);
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
        {
            error = Format.Failure(exception);
        }

        loaded = true;
    }
    // end-snippet

    static string Band(int score) =>
        score switch
        {
            >= 70 => "high",
            >= 30 => "middling",
            _ => "low"
        };
}
