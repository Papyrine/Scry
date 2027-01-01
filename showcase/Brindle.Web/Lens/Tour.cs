namespace Brindle.Web.Lens;

/// <summary>A page of the staff app, as the tour sends somebody to it.</summary>
/// <param name="Page">The page's component, which is also the name of its file.</param>
/// <param name="Href">Where a link to it goes, relative to the app.</param>
/// <param name="How">What to do there, where arriving is not enough.</param>
public sealed record Place(string Name, string Page, string Href, string How);

/// <summary>Something Scry does for Brindle that no page of the staff app shows.</summary>
/// <param name="Where">The part of Brindle that uses it.</param>
/// <param name="Page">Brindle's own page about that part, in <c>showcase/docs</c>.</param>
/// <param name="Doc">The page of Scry's documentation that covers it.</param>
public sealed record Elsewhere(string Name, string Summary, string Where, string Page, string Doc);

/// <summary>
/// Where each feature in the catalog can be seen. The tour page and the feature map in the docs
/// are both written from this, and a test holds it to what the pages themselves say they use.
/// </summary>
public static class Tour
{
    public static Place Workboard { get; } = new(
        "The workboard",
        "Workboard",
        "",
        "Search it, scroll it, and choose Archive as a supervisor.");

    public static Place Claim { get; } = new(
        "A claim",
        "ClaimPage",
        "",
        "Open any claim from the workboard. Sign in as someone else and open the same one.");

    public static Place Dashboard { get; } = new(
        "The dashboard",
        "DashboardPage",
        "dashboard",
        "For staff. Each desk is shown its own figures.");

    public static Place Lodge { get; } = new(
        "Lodge a claim",
        "LodgePage",
        "lodge",
        "For an adjuster. Send the form with something wrong in it.");

    public static Place Desk { get; } = new(
        "Running the desk",
        "DeskPage",
        "desk",
        "For a supervisor. Start the month-end freeze, or move a caseload.");

    // begin-snippet: brindleTourPlaces
    /// <summary>What each page uses. The same lists as the regions on that page, taken together.</summary>
    public static IReadOnlyDictionary<Place, IReadOnlyList<Feature>> Uses { get; } =
        new Dictionary<Place, IReadOnlyList<Feature>>
        {
            [Workboard] =
            [
                Features.TypedQueries, Features.Projections, Features.Functions, Features.KeysetPaging,
                Features.RowPolicies, Features.Masks, Features.QueryFilters, Features.Capabilities,
                Features.Batching, Features.Caching, Features.LiveQueries, Features.ChangeSignals
            ],
            [Claim] =
            [
                Features.TypedQueries, Features.Projections, Features.RowPolicies, Features.Masks,
                Features.QueryFilters, Features.Batching, Features.Caching, Features.DerivedTypes,
                Features.Joins, Features.Attachments, Features.BinaryTransfer, Features.Commands,
                Features.CommandCapabilities, Features.CommandReasons, Features.Validation,
                Features.CarriedCommands, Features.ReadOnly, Features.LiveQueries, Features.ChangeSignals,
                Features.SignalR, Features.DisclosureAudit
            ],
            [Dashboard] =
            [
                Features.Functions, Features.RowPolicies, Features.Masks, Features.Batching,
                Features.Aggregates, Features.Grouping, Features.SetOperations, Features.Views,
                Features.PocoSources, Features.Caching, Features.LiveQueries
            ],
            [Lodge] =
            [
                Features.Caching, Features.Commands, Features.CommandReasons, Features.Validation,
                Features.Transactions
            ],
            [Desk] =
            [
                Features.TypedQueries, Features.Commands, Features.CommandReasons, Features.Validation,
                Features.CarriedCommands, Features.Mailbox, Features.ReadOnly
            ]
        };
    // end-snippet

    /// <summary>The pages a feature can be seen on, in the order a tour would visit them.</summary>
    public static IReadOnlyList<Place> Places(Feature feature) =>
        Uses
            .Where(_ => _.Value.Contains(feature))
            .Select(_ => _.Key)
            .ToList();

    /// <summary>What is not on a page of this app, and where in Brindle it is.</summary>
    public static IReadOnlyList<Elsewhere> Elsewhere { get; } =
    [
        new(
            "Streaming",
            "A long answer read a row at a time as it arrives, and stopped part way without the server reading the rest.",
            "brindle export, in the operations tool",
            "cli.md",
            "querying.md"),
        new(
            "The TypeScript client",
            "The same queries, commands, live queries and files from TypeScript, generated from the server's description of itself.",
            "The customer portal, at /portal",
            "portal.md",
            "typescript.md"),
        new(
            "The debug sidecar",
            "Every exchange the app has made with the server, with its request, its answer and the headers of both, and every query held open with each answer it was given.",
            "Over any page of the staff app: the Scry button in the corner, or Alt+Q, while the Lens is on",
            "lens.md",
            "sidecar.md"),
        new(
            "The disclosure explorer",
            "The record of what was sent, read back in a browser: who was sent a person's data, and the answer each of them was given.",
            "The record, at /audit, for the privacy officer",
            "audit.md",
            "disclosure-audit.md"),
        new(
            "MCP",
            "An agent asks through the same policies and masks as the person it works for, and is named beside them in the record.",
            "/api/mcp, with an agent's key",
            "agents-and-explorer.md",
            "mcp.md"),
        new(
            "The query explorer",
            "A page to write a query in and run it, with completion from the model as this caller may read it.",
            "/api/explorer, for staff",
            "agents-and-explorer.md",
            "explorer.md"),
        new(
            "Schema versions",
            "A client built against an older contract is still answered, a renamed member is still found by its old name, and a page left behind is told so.",
            "Three released contracts, and the banner over a stale page",
            "contracts.md",
            "schema-versioning.md"),
        new(
            "Limits on a hostile client",
            "Every request is checked against an allow-list and a set of limits before anything is run, whatever the client that sent it.",
            "Every host, and a test for each refusal",
            "security.md",
            "security.md"),
        new(
            "Auditing and telemetry",
            "Each request is handed to an auditor with its caller and its outcome, and timed and counted for whatever collects telemetry.",
            "The request log, and the Aspire dashboard when run locally",
            "audit.md",
            "observability.md")
    ];
}
