namespace Brindle.Web.Lens;

/// <summary>One Scry feature, as the Lens describes it.</summary>
/// <param name="Key">A stable name: what a region is tagged with, and what the tests look for.</param>
/// <param name="Summary">One sentence on what it does for the screen it is on.</param>
/// <param name="Doc">The page of Scry's documentation that covers it.</param>
public sealed record Feature(string Key, string Name, string Summary, string Doc);

/// <summary>
/// Every feature the Lens can name. A region is tagged with entries from here and nowhere else, so
/// the badges, the tour and the feature map in the docs are one list that cannot drift apart.
/// </summary>
public static class Features
{
    public static Feature TypedQueries { get; } = new(
        "typed-queries",
        "Typed LINQ",
        "Written as ordinary LINQ against generated types, captured in the browser and sent as a restricted syntax tree. It runs on the server, as SQL.",
        "querying.md");

    public static Feature Projections { get; } = new(
        "projections",
        "Projection",
        "The query names the members it wants, across navigations. Only those columns are read, and only those values are sent.",
        "querying.md");

    // begin-snippet: brindleLensFeature
    public static Feature RowPolicies { get; } = new(
        "row-policies",
        "Row policies",
        "The server narrows this to the rows you may read before anything the query asked is applied. " +
        "Sign in as someone else and the same query answers differently.",
        "policies.md");
    // end-snippet

    public static Feature QueryFilters { get; } = new(
        "query-filters",
        "Query filters",
        "Archived claims are hidden by the model's own filter, the same for every caller, and lifted only for a query allowed to.",
        "query-filters.md");

    public static Feature Masks { get; } = new(
        "masks",
        "Masked values",
        "Some members here are shown to some callers and read as null to everyone else, wherever a query reads them: " +
        "returned, filtered on, ordered by or added up. \"Not shown\" marks a value the server kept back.",
        "masking.md");

    public static Feature Batching { get; } = new(
        "batching",
        "One round trip",
        "The parts of this page were asked in one request. Each query in it is checked, narrowed and answered " +
        "exactly as it would be sent alone.",
        "batching.md");

    public static Feature DerivedTypes { get; } = new(
        "derived-types",
        "Derived types",
        "Third parties, witnesses and claimants are one table. A query narrowed to one kind can name that kind's own members.",
        "querying.md");

    public static Feature Joins { get; } = new(
        "joins",
        "Joins",
        "Two sources joined by the client's query. Each side is narrowed by its own row policies first, " +
        "so a join can find nothing a direct query of either side would not.",
        "querying.md");

    public static Feature Functions { get; } = new(
        "functions",
        "Functions",
        "The search is matched on the server with Contains, one of a closed set of functions a query may call. " +
        "What was typed travels as a value, and is never part of the query.",
        "querying.md");

    public static Feature KeysetPaging { get; } = new(
        "keyset-paging",
        "Keyset paging",
        "Each page comes with a sealed cursor, and the next page is a seek to the row the last one ended on. " +
        "The hundredth page costs what the first did.",
        "paging.md");

    public static Feature Capabilities { get; } = new(
        "capabilities",
        "Capabilities",
        "The server said whether you may do something that is not a query, and the page offers it or leaves it out. " +
        "That is advice to the page: the server decides again when it is asked for.",
        "capabilities.md");

    public static Feature Aggregates { get; } = new(
        "aggregates",
        "Aggregates",
        "Each figure is a query that ends in a count or a sum. The database works it out over the rows you may read, " +
        "and one number is sent: no claim came to the browser to be counted.",
        "querying.md");

    public static Feature Grouping { get; } = new(
        "grouping",
        "Grouping",
        "Grouped on the server, by a key the query names, with a count and a sum for each group. " +
        "A group holds only rows you may read, so the same query is a different breakdown to each desk.",
        "querying.md");

    public static Feature Views { get; } = new(
        "views",
        "Database views",
        "Read from a view written in SQL, which the model opts in like a table. It has no key and nothing can be written to it, " +
        "and a row policy narrows it like any other source.",
        "annotations.md");

    public static Feature PocoSources { get; } = new(
        "poco-sources",
        "Sources with no table",
        "These rows are not in the database. The server holds them in memory and answers the same typed query over them, " +
        "checked against the same allow-list.",
        "annotations.md");

    public static Feature SetOperations { get; } = new(
        "set-operations",
        "Set operations",
        "Two sources put together as one list. Each side is narrowed by its own row policies and given the one shape " +
        "before they are combined, so the list holds nothing a query of either side would not.",
        "querying.md");

    public static Feature Caching { get; } = new(
        "caching",
        "304 Not Modified",
        "What this part asks travels as a URL, so the browser keeps the answer and sends its tag the next time. " +
        "While nothing has been written the server answers with a status and no rows.",
        "caching.md");

    public static Feature Attachments { get; } = new(
        "attachments",
        "Attachments",
        "No query read these files. Each row came with a handle, and a file is fetched by its row's key when somebody " +
        "opens it, in a request the server decides afresh.",
        "attachments.md");

    public static Feature BinaryTransfer { get; } = new(
        "binary-transfer",
        "Binary parts",
        "The previews came with their rows as the bytes they are, in a part of their own beside the JSON, and not as " +
        "text a third longer.",
        "annotations.md");

    public static Feature Commands { get; } = new(
        "commands",
        "Commands",
        "A write is a message: a small class in the model, sent by name. The server binds it into its own class, " +
        "checks who is asking and which row it is aimed at, and only then runs the handler. Nothing here writes a row directly.",
        "commands.md");

    public static Feature CommandCapabilities { get; } = new(
        "command-capabilities",
        "Can and WhyNot",
        "Whether each button is on was read with the row, as two of its members: the command's own policy, run in the database " +
        "for this caller and this row. Sending the command anyway is decided by the same policy again.",
        "command-policies.md");

    public static Feature CommandReasons { get; } = new(
        "command-reasons",
        "Refusals with reasons",
        "A command refused says why, in words written for the person: over your authority, already closed. " +
        "A row the caller cannot read gives no reason at all, since it is not there.",
        "command-policies.md");

    public static Feature Validation { get; } = new(
        "validation",
        "Validation",
        "What was typed is checked on the server, by the command's attributes and then by a validator that can read the database. " +
        "Every problem comes back at once, each naming its field and, in a list, its line.",
        "commands.md");

    public static Feature CarriedCommands { get; } = new(
        "carried-commands",
        "Work handed on",
        "Some commands outlast the request. The API checks them, puts them on a queue, and answers that they were accepted; " +
        "a worker does them, and the outcome finds its way back to whoever asked.",
        "commands-wolverine.md");

    public static Feature Mailbox { get; } = new(
        "mailbox",
        "Command mailbox",
        "The server keeps each caller's accepted commands and their outcomes for them, so work sent from one tab is listed " +
        "in every other, and survives the browser closing or a node restarting.",
        "command-mailbox.md");

    public static Feature ReadOnly { get; } = new(
        "read-only",
        "Read-only mode",
        "One policy can stop every write at once, with a reason. While it does, every button here is off and says so, " +
        "except the commands the model marks as allowed all the same.",
        "commands.md");

    public static Feature Transactions { get; } = new(
        "transactions",
        "One transaction",
        "The checks, the handler and everything it saved run inside one transaction. A command that fails half way leaves nothing behind.",
        "commands.md");

    public static Feature LiveQueries { get; } = new(
        "live-queries",
        "Live query",
        "This is also held open: the same query, answered again whenever its answer is no longer what was sent. " +
        "Each run goes through the row policies and masks afresh, so nobody is told of a change they may not read.",
        "live-queries.md");

    public static Feature ChangeSignals { get; } = new(
        "change-signals",
        "Change signals",
        "The server runs a held query again when a write touches a table it read: at once on the node that wrote, " +
        "and within a second on every other, which watch the database's own change marker. No message bus is involved.",
        "live-queries.md");

    public static Feature SignalR { get; } = new(
        "signalr",
        "SignalR transport",
        "Held queries travel over one web socket to a hub, which they all share. The Live chip in the top bar swaps that for " +
        "a held response each, as server-sent events. The queries, the policies and the answers are the same either way.",
        "live-queries.md");

    public static Feature DisclosureAudit { get; } = new(
        "disclosure-audit",
        "Disclosure audit",
        "What you are reading here was written to a record before it was sent: which rows, which members, to whom and when. " +
        "The privacy officer can ask that record who has seen this person, and read back the answer each of them was given.",
        "disclosure-audit.md");

    public static IReadOnlyList<Feature> All { get; } =
    [
        TypedQueries,
        Projections,
        Functions,
        KeysetPaging,
        RowPolicies,
        Masks,
        QueryFilters,
        Capabilities,
        Batching,
        DerivedTypes,
        Joins,
        Aggregates,
        Grouping,
        SetOperations,
        Views,
        PocoSources,
        Caching,
        Attachments,
        BinaryTransfer,
        Commands,
        CommandCapabilities,
        CommandReasons,
        Validation,
        Transactions,
        CarriedCommands,
        Mailbox,
        ReadOnly,
        LiveQueries,
        ChangeSignals,
        SignalR,
        DisclosureAudit
    ];
}
