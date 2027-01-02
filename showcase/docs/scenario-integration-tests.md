# Scenario 2: integration tests

Brindle as it is deployed. Every host is its own process, started from the DLL the build wrote: two API nodes and the gateway in front of them, over one database. The tests reach it the way a caller does, over HTTP through the gateway and with a browser.

```
dotnet test --project showcase/Brindle.IntegrationTests
```

It needs what [scenario 1](scenario-tests.md) needs. The first run also downloads the Chromium build Playwright drives, which takes a minute and is then cached. The build runs [the customer portal](portal.md#building-and-running-it)'s build too, which needs Node; `-p:BrindlePortal=false` leaves the portal and its tests out. The project runs in about fifteen seconds.

The browser tests alone, or everything but them:

```
dotnet test --project showcase/Brindle.IntegrationTests --treenode-filter "/*/*/*/*[Category=Browser]"
dotnet test --project showcase/Brindle.IntegrationTests --treenode-filter "/*/*/*/*[Category!=Browser]"
```


## What is started

`Topology` is the running application: a database cloned from the same template scenario 1 uses, a second database for the queues and the mailbox, a third for the record of what is sent, a worker, two API nodes started together, the audit host, and a gateway told where they are. The second and the third are each made once, as the migrator makes them, and copied for every `Topology` after that, as the first is.

<!-- snippet: brindleTopology -->
<a id='snippet-brindleTopology'></a>
```cs
public async Task InitializeAsync()
{
    var launch = Interlocked.Increment(ref launches);
    database = await TestDatabase.Build($"Launch{launch}");

    // The queues and the mailbox, in a database of their own, made as the migrator makes them.
    messages = await TestDatabase.Messages($"Launch{launch}Messages");

    // The record of what is sent, in a third: beside the claims, every answer recorded would
    // be a write there, and no client would be told its copy still stands.
    record = await TestDatabase.Record($"Launch{launch}Record");

    Worker = await HostProcess.Start("Brindle.Worker", "/health/ready", Settings("worker"));
    Nodes = await Task.WhenAll(StartNode("node-a"), StartNode("node-b"));
    Audit = await HostProcess.Start("Brindle.Audit", "/health/ready", Settings("audit"));

    Gateway = await HostProcess.Start(
        "Brindle.Gateway",
        "/health/live",
        new Dictionary<string, string?>
        {
            ["Gateway:Api"] = string.Join(';', Nodes.Select(_ => _.Url)),
            ["Gateway:Audit"] = Audit.Url,

            // The customer portal, as this project's build left it.
            ["Gateway:Portal"] = Builds.Portal,

            // Asked every second, so that a test of a node leaving is not mostly waiting.
            ["Gateway:HealthSeconds"] = "1",

            // In Development every file is served to be asked for again, so that an edit shows
            // at once. These tests run the build a deployment runs, and are told what it tells
            // a browser to keep.
            ["EnableStaticAssetsDevelopmentCaching"] = "true",
            ["Logging:LogLevel:Default"] = "Warning"
        });
}

Task<HostProcess> StartNode(string name) =>
    HostProcess.Start("Brindle.Api", "/health/ready", Settings(name));

/// <summary>What every host of this topology is started with, for a test that starts one more.</summary>
public virtual Dictionary<string, string?> Settings(string name) =>
    new()
    {
        [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = database.ConnectionString,
        [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
        [$"ConnectionStrings:{BrindleDatabase.RecordConnectionName}"] = record,
        [Brindle.Server.BrindleRecord.KeySetting] = recordKey,
        ["Messaging:Transport"] = "SqlServer",
        ["Brindle:Node"] = name,
        ["Brindle:CursorKey"] = cursorKey,
        ["Brindle:Lens:Explain"] = "true",
        ["Brindle:Lens:Delay"] = "true",
        ["Brindle:Explorer"] = "true",
        ["Brindle:Agents:0:Name"] = "claims-assistant",
        ["Brindle:Agents:0:Key"] = AgentKey,
        ["Brindle:Agents:0:As"] = "dana",

        // The moment the seed was written at, so that what a test writes is dated the same on
        // every run, and reads on a page as the browser's pinned clock expects.
        ["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", CultureInfo.InvariantCulture),

        // The stand-ins for the bank and the screening run, slow enough to be seen waiting.
        ["Brindle:Work:BankDelay"] = BankDelay.ToString(),
        ["Brindle:Work:ScreeningDelay"] = "00:00:01",
        ["Logging:LogLevel:Default"] = "Warning"
    };
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/Topology.cs#L62-L131' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTopology' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each host is `dotnet <its DLL>`, run from its own output folder, on a port the operating system had free, and configured through its environment and nothing else. That is how a deployment starts it. The hosts are built with this project and never referenced by it: a test that could call into a host's code would no longer be a test of the process.

Most tests share one topology for the run. A test that stops a node, or needs a deployment nobody has signed in to, asks for one of its own.

A host is stopped by ending its process, and only its process:

<!-- snippet: brindleStopHost -->
<a id='snippet-brindleStopHost'></a>
```cs
public Task Stop()
{
    if (process is not {HasExited: false} running)
    {
        return Task.CompletedTask;
    }

    // The process alone, and never what it started. LocalDB runs an instance's engine as a child
    // of whichever process first asked for it: ending that process's tree ends the database under
    // every other host still using it.
    running.Kill();
    return running.WaitForExitAsync();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/HostProcess.cs#L109-L123' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleStopHost' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## More than one node

`NodeTests` are each a way of catching a node that kept something of its own: that the gateway shares requests between the two, that a sign-in made on one is read by the other, that both answer the same question the same, and that a caller who has not signed in is refused through the gateway as directly.

Every response from the API names the node that wrote it in a `Brindle-Node` header, and the tests' HTTP handler keeps the list. That is how a test can say "answered by `node-a`".

`FailoverTests` stops a node and starts it again:

<!-- snippet: brindleFailover -->
<a id='snippet-brindleFailover'></a>
```cs
[Test]
public async Task ANodeThatStopsIsLeftOutAndOneThatReturnsIsUsedAgain()
{
    var desk = await Topology.As("marcus");
    var leaving = Topology.Nodes[1];

    await leaving.Stop();

    // The gateway finds out by asking: a request or two may be sent to the node that has gone
    // before it is left out. After that, everything is answered, and by the node that stayed.
    // The caller is still signed in, on a cookie the other node may have written.
    await Until(desk, answers => answers.All(_ => _ == "node-a"));

    await leaving.Start();

    await Until(desk, answers => answers.Contains("node-b"));
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/FailoverTests.cs#L10-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFailover' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`WorkerTests` covers the work a node hands on: a payment approved by one person and issued by another through the worker, a command accepted by one node and followed from the other, work that waits for a worker that is down, and a worker started the way a deployment starts one. They write, so the class has a topology of its own. [Messaging](messaging.md) quotes each.

`CommandJourneyTests` does the same from a browser, also on a topology of its own, whose bank is slow enough for a page to be seen waiting. [Commands](commands.md#in-the-staff-app) and [Messaging](messaging.md#tests) quote those.

`RecordNodeTests` has each node answer a caller and reads both answers out of the one record, connects an agent through the gateway over MCP, and holds the audit host to the privacy officer. `AuditJourneyTests` has the privacy officer ask the record who was sent a claim, in a browser. Each has a topology of its own, since the record is whatever has been asked so far. [The record](audit.md#tests) and [Agents](agents-and-explorer.md) quote them.

`LiveNodeTests` holds a query open on one node and writes on the other, has the worker do the writing, stops and starts a node under a held query, and opens the hub through the gateway. `LiveJourneyTests` signs two people in to two browsers and has one watch what the other does. Each has a topology of its own. [Live queries](live.md#tests) quotes them.

`FirstSignInTests` is the test of a bug this topology found. A node with no signing key makes one, so two nodes asked for their first sign-in in the same moment each made one, and each then wrote cookies the other could not read. [Security](security.md#signing-keys) has the fix. The test asks for the failure directly: eight sign-ins at once, half on each node, and each cookie then shown to the node that did not write it.


## The migrator

`MigratorTests` runs `Brindle.Migrator` as a deployment does: its own process, handed an empty database. It checks that a first run applies every migration and seeds, that a second run applies none and leaves the data alone, and that the schema the process built is the schema every other test runs on. That schema is a snapshot, so a migration shows up in review as the change it makes. See [Database](database.md).


## The browser

`StaffAppTests` drives the staff app in headless Chromium, through the gateway. The nodes behind every browser test answer only the queries Brindle's clients were recorded asking ([a server that answers nothing else](contracts.md#a-server-that-answers-nothing-else)).

<!-- snippet: brindleBrowserTest -->
<a id='snippet-brindleBrowserTest'></a>
```cs
[Test]
public async Task TheSamePageIsADifferentDeskForSomeoneElse()
{
    var page = await SignedIn("harriet");
    await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your claims");
    await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("2 open");

    // Switching is a sign-in as someone else, and the page starts again: nothing answered for
    // one caller is left on screen for the next.
    await page.Locator(".persona-button").ClickAsync();
    await page.Locator(".persona-item", hasText: "Reyes Roofing").ClickAsync();
    await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your jobs", timeout: slow);

    await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("1 open");

    // A firm is told whose roof it is, and never what was claimed for it: its desk has no
    // column for a value the server would not send.
    var board = page.Locator("[data-testid='workboard']");
    await Assertions.Expect(board.Locator(".row")).ToContainTextAsync("Harriet Lowe");
    await Assertions.Expect(board.Locator("thead")).Not.ToContainTextAsync("Claimed");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/StaffAppTests.cs#L30-L52' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every page a test opens is the same page on every machine:

<!-- snippet: brindleBrowserPage -->
<a id='snippet-brindleBrowserPage'></a>
```cs
protected async Task<IPage> Open(string path = "")
{
    var context = await Browsers.Browser.NewContextAsync(
        viewportSize: Desktop,
        locale: "en-GB",
        timezoneId: "UTC");
    var page = await Watched(context);
    await page.GotoAsync($"{Running.Url}/{path}");

    await page.Locator(".signin, .shell").First.WaitForAsync(timeout: slow);
    return page;
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/BrowserTests.cs#L116-L129' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- **A fixed size, locale and time zone**, so that layout and dates do not depend on the machine.
- **A fixed clock.** The page's `Date.now()` is the moment the seed was written at, and Blazor's clock in the browser follows it. "Due in 9 days" reads the same next year.
- **A console error fails the test**, whatever else the test saw: a refused script, a missing file, an exception out of the app. The one exception is a request a Debug build makes for hot-reload settings that only `dotnet watch` serves.

`ClaimPageTests` opens a claim the way a person does, from its row on the workboard, and holds four things about it that only a browser can say. Its address opens it again after a reload, on whichever node answers. The whole page is one round trip, counted by the browser: see [Queries](queries.md#held-to-one-round-trip). The same address is a different page for the customer and for the firm doing the repair. And a claim that is not the caller's is not there.


## Screenshots

`ScreenshotTests` holds what the app looks like. Each baseline is a `*.verified.png` beside the test, and it is also the picture these pages show: they point straight at the verified file.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardAsACustomer.verified.png" border="1" alt="The workboard as a customer, listing her own two claims">

To change one, change the app, let the test fail, look at the received file, and move it over the verified one. Never replace a baseline by hand.

A page longer than a screen is captured on a taller screen and not with Playwright's full-page capture: the rail is as tall as the screen, and would stop partway down the picture.

What the foot of the rail says of the app, its version, its memory and its size, is true of one build and one run. A picture is given the same words for them every time, as it is for how long the Lens says an answer took. `StaffAppTests.TheRailSaysWhichVersionItIsAndWhatItCostsTheBrowser` is the test of what they really say.

Images are compared by how they look and not byte for byte, and text is drawn in grayscale, because Chromium's subpixel colour fringing differs between one browser session and the next. The comparison is held at a similarity of 0.999, much closer than Verify's default. Against the default, a page that had gained a chip in its Lens bar scored 0.994 and passed as the picture of itself. The baselines were made on Windows, which is one of the two reasons CI runs there.


## When it fails for no reason of the test's

| What is seen | Why | What to do |
| --- | --- | --- |
| `Brindle.Api has not been built for Debug` | The hosts are started from their build output, and there is none for this configuration | `dotnet build showcase/Showcase_Brindle.slnx -p:GeneratePackageOnBuild=false` |
| Every browser test times out, after a change to the staff app's assemblies | Stale integrity hashes in the static web assets, which the library's own browser suite is also prone to | Delete `showcase/*/bin` and `showcase/*/obj`, and build again |
| Browser tests fail together on `still waiting on run dependencies` | The staff app took more than ten seconds to start, which a Debug build's runtime logs as an error. Too much was starting at once: `EightAtOnce` keeps this project to eight tests, and another suite or a build beside it adds to that | Run the suite by itself, or with a lower `--maximum-parallel-tests` |
| A browser test fails on `A query on … is not a trusted query` | A page asked for something that is not in `showcase/contracts/trusted.json`. Tests share their nodes, so the page may be another test's | Add what the line names to `Corpus.Record`, and run `Brindle.Tests` to write the files again |
| A host "exited before it was ready" | Its own output says why, and is in the failure's message | Read the last lines of that message |
| Ports or processes left behind after a run that was killed | The run could not stop what it started | End the `dotnet` processes whose command line names a `Brindle.*.dll` |


## In CI

[`showcase.yml`](../../.github/workflows/showcase.yml) runs this project after scenario 1, over the same Release build, with at most four tests at once in place of the eight a developer's machine runs: what a running browser test costs is a started WebAssembly runtime, and a four-core agent given more of them than that times out. Playwright's browsers are cached between runs. [`localdb.ps1`](../../.github/localdb.ps1) puts the databases on the faster of the agent's two drives first: on the other, several topologies starting at once waited for the disk until logins timed out.
