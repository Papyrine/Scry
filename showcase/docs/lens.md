# The Lens

Brindle is a demonstration of Scry that looks like an application, which leaves a question on every screen: which part of this did Scry do? The Lens answers it in place. Turned on, it outlines each part of the screen that a query answered and names the features behind it. Turned off, which is how the app starts, it is not there at all.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardWithTheLensOn.verified.png" border="1" alt="The workboard with the Lens on: the search, the filters and the table of claims are outlined and labelled Claims, with the chips Typed LINQ, Projection, Functions, Keyset paging, One round trip, Row policies, Masked values, Query filters and Capabilities">


## Turning it on

- The **Lens** button in the top bar.
- A link: `?lens=1` on any address turns it on, and `?lens=0` off, as the button would.

The choice is remembered in the browser's local storage, so it survives a reload and a new sign-in. A browser that refuses storage still gets the Lens, and forgets it.


## What it shows

Each instrumented part of a page is a region. With the Lens on, a region is outlined, named, and carries a chip for each feature at work in it. Hovering over a chip says in a sentence what that feature is doing for this part of the screen.

A page is as many regions as it has parts that were asked for differently. A claim's page has seven:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimWithTheLensOn.verified.png" border="1" alt="A claim with the Lens on: the claim, its notes, documents, payments and repair work, the customer and policy, and the other people are each outlined and carry their own chips, among them One round trip, Joins, Masked values and Derived types">

And the dashboard has six, since no two parts of it were asked for the same way:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.DashboardWithTheLensOn.verified.png" border="1" alt="An adjuster's dashboard with the Lens on: the headline figures, the regions, the kinds of loss, the payments, the catastrophes and the latest are each outlined and carry their own chips, among them Aggregates, Database views, Grouping, Sources with no table and Set operations">

This is the first stage of it. An inspector for a region (the LINQ as written, the request on the wire, what came back and what the server did with it), a timeline of every exchange, and a tour of every feature are planned and not built.


## Off means absent

A region with the Lens off renders its content and nothing else: no wrapper element, no attribute, no class. A page marked up for the Lens measures and looks exactly as it would without it, which is what lets the markup stay in every page.

<!-- snippet: brindleLensOff -->
<a id='snippet-brindleLensOff'></a>
```cs
[Test]
public async Task OffARegionIsItsContentAndNothingElse()
{
    await using var context = await PageHost.SignedIn("priya");

    var region = context.Render<LensRegion>(
        _ => _
            .Add(region => region.Name, "Anything")
            .Add(region => region.Features, features)
            .AddChildContent("<p>inside</p>"));

    // Not "close to": identical. A page wrapped in regions measures and looks exactly as it
    // would without them, which is what lets the Lens be left in every page.
    region.MarkupMatches("<p>inside</p>");
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LensTests.cs#L8-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensOff' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`WorkboardPageTests.WithTheLensOffThePageCarriesNoTraceOfIt` says the same of a whole page.


## Marking up a page

A page wraps a part of itself in a `LensRegion`, names it, and lists its features. The workboard's table is one region:

```razor
<LensRegion Name="Open claims" Features="features">
```

The component is short enough to read whole:

<!-- snippet: Lens/LensRegion.razor -->
<a id='snippet-Lens/LensRegion.razor'></a>
```razor
@implements IDisposable
@inject LensState Lens

@* With the Lens off this renders its content and nothing else: no wrapper, no attribute, so a page
   looks and measures exactly as it would without it. *@
@if (Lens.On)
{
    <section class="lens-region" data-lens-region="@Name">
        <header class="lens-region-head">
            <span class="lens-region-name">
                <Iconify Value="Lucide.ScanEye" Width="14" Height="14" />
                @Name
            </span>
            <span class="lens-chips">
                @foreach (var feature in Features)
                {
                    <span class="lens-chip" data-lens-feature="@feature.Key" title="@feature.Summary">@feature.Name</span>
                }
            </span>
        </header>
        @ChildContent
    </section>
}
else
{
    @ChildContent
}

@code {

    /// <summary>What this part of the screen is, in a word or two.</summary>
    [Parameter, EditorRequired]
    public string Name { get; set; } = "";

    /// <summary>The features at work in it.</summary>
    [Parameter, EditorRequired]
    public IReadOnlyList<Feature> Features { get; set; } = [];

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    protected override void OnInitialized() =>
        Lens.Changed += StateHasChanged;

    public void Dispose() =>
        Lens.Changed -= StateHasChanged;

}
```
<sup><a href='/showcase/Brindle.Web/Lens/LensRegion.razor#L1-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-Lens/LensRegion.razor' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## One catalog

Every feature the Lens can name is an entry in one list, `Features` in `Brindle.Web/Lens/Feature.cs`. An entry has a stable key, a name for its chip, a sentence for its tooltip, and the page of Scry's documentation that covers it.

<!-- snippet: brindleLensFeature -->
<a id='snippet-brindleLensFeature'></a>
```cs
public static Feature RowPolicies { get; } = new(
    "row-policies",
    "Row policies",
    "The server narrows this to the rows you may read before anything the query asked is applied. " +
    "Sign in as someone else and the same query answers differently.",
    "policies.md");
```
<sup><a href='/showcase/Brindle.Web/Lens/Feature.cs#L27-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensFeature' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A region is tagged with entries from that list and nowhere else, so the chips on a page and the list of what Brindle demonstrates cannot drift apart. `LensTests.EveryFeatureHasAKeyOfItsOwnAndADocThatExists` fails when two entries share a key, or when an entry names a page of documentation that is not there.

| Key | Chip | Says |
| --- | --- | --- |
| `typed-queries` | Typed LINQ | The query is ordinary LINQ against generated types, captured in the browser and run on the server as SQL |
| `projections` | Projection | The query names the members it wants, and only those columns are read and sent |
| `functions` | Functions | The search is matched on the server with one of a closed set of functions a query may call, and what was typed travels as a value |
| `keyset-paging` | Keyset paging | Each page comes with a sealed cursor, and the next page is a seek to the row the last one ended on |
| `row-policies` | Row policies | The server narrowed the answer to what this caller may read before anything the query asked |
| `masks` | Masked values | Some values here are sent to some callers and not to others, and read as null for the rest wherever a query reads them |
| `query-filters` | Query filters | Archived claims are hidden by the model's own filter, the same for every caller |
| `capabilities` | Capabilities | The server said whether this caller may do something that is not a query, and the page offers it or leaves it out |
| `batching` | One round trip | Everything on the page was asked for in one request, each query answered for itself |
| `derived-types` | Derived types | One table holds several kinds of row, and the query narrowed to one kind to read its own members |
| `joins` | Joins | Two sources matched on the server, each narrowed by its own row policy first |
| `aggregates` | Aggregates | Each figure is a query that ends in a count or a sum, worked out by the database and sent as one number |
| `grouping` | Grouping | Grouped on the server by a key the query names, with a count and a sum for each group |
| `set-operations` | Set operations | Two sources put together as one list, each narrowed by its own row policy and given the one shape first |
| `views` | Database views | Read from a view written in SQL, which the model opts in like a table |
| `poco-sources` | Sources with no table | The rows are held in memory by the server, and the same typed query is answered over them |
| `caching` | 304 Not Modified | Reference data here was asked for as a URL, and asked again the server says only whether it has changed |
| `attachments` | Attachments | No query read these files: each row came with a handle, and a file is fetched by its key when somebody opens it |
| `binary-transfer` | Binary parts | The previews came with their rows as bytes, in a part of their own beside the JSON |


## Tests

| Test | Holds |
| --- | --- |
| `LensTests.OffARegionIsItsContentAndNothingElse` | Off is absent |
| `LensTests.OnItNamesItsFeatures` | What a region renders when on, as a snapshot |
| `LensTests.TogglingRedrawsEveryRegion` | The button reaches regions already on screen |
| `WorkboardPageTests.WithTheLensOnTheTableSaysWhatIsBehindIt` | The workboard's region carries its ten features |
| `ClaimPageTests.WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt` | Each of a claim's seven regions and its features, as a snapshot |
| `DashboardPageTests.WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt` | Each of the dashboard's six regions and its features, as a snapshot |
| `StaffAppTests.TheLensIsOffUntilAskedForAndThenRemembered` | In a browser: off at first, on after a click, still on after a reload |
| `StaffAppTests.ALinkCanTurnTheLensOn` | `?lens=1` |
