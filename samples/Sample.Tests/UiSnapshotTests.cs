// Eight at a time, against TUnit's default of as many as the machine's cores allow. What a running test
// costs here is a booted WASM runtime, so the ceiling is the agent's memory rather than the machine's
// cores, and a core's worth of workers apiece is the "sbrk failed to allocate" BrowserFixture warns
// about arriving all at once. Eight is where the wall clock stops falling anyway: twelve measured
// within noise of it.
[assembly: ParallelLimiter<EightAtOnce>]

// Drives the live WebAssembly UI in a headless browser, asserting behaviour and snapshotting the
// rendered markup as text. The pixel snapshots live in UiScreenshotTests.
// Categorised "Browser" so a run can opt out: the browser download and WASM boot are heavier than
// the in-process tests.
// Its tests run in parallel with each other: the cost of one is a WASM boot that the machine spends
// mostly waiting on, and a page opened through the fixture already carries a context — and so a
// storage — of its own, which is what keeps two of them from meeting. A test of what the explorer does
// once it is open borrows one with SharedExplorerAsync, and most of the time boots nothing.
[Category("Browser")]
public class UiSnapshotTests :
    BrowserFixture
{
    [Test]
    public async Task HomePage()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(BaseUrl);

        // Wait until the WebAssembly app has run its queries and rendered the result tables.
        await page.WaitForSelectorAsync("table tbody tr");
        await Assertions.Expect(page.Locator("table")).ToHaveCountAsync(4);

        // And the attachments, which are fetched one at a time after the rows rendered — a snapshot
        // taken on the tables alone could catch the page mid-fetch.
        await page.WaitForSelectorAsync("[data-testid='faces'][data-fetched='true']");

        // Just the app's own markup, and as text: this is the snapshot that stays readable in a diff
        // and portable across machines. UiScreenshotTests.SampleHomePage captures the same page as a
        // rendering, whole document and pixels included.
        var rendered = await page.Locator("#app").InnerHTMLAsync();
        await Verify(rendered);
    }

    // The explorer fetches GET {route}/introspect on load to learn the queryable schema. Exercises the
    // endpoint end-to-end (routing, Development guard, ScryJson serialization) against the live server.
    [Test]
    public async Task ExplorerIntrospectionEndpoint()
    {
        using var http = new HttpClient();
        var json = await http.GetStringAsync($"{BaseUrl}/scry/introspect");

        // Stays a file. The introspection document is minified, so it is a single line and slips under
        // the global inline maxLines, but that line is ~4.8k characters — unreadable inlined, and this
        // is the one snapshot here that records a wire contract worth reviewing as a diff.
        await Verify(json)
            .NotInline();
    }

    // Every embedded asset, and the host page, carries an ETag and asks to be revalidated: an
    // unchanged asset is a 304 on the next visit rather than a download of the Roslyn bundle, and a
    // changed one is new bytes rather than a stale copy failing the boot manifest's integrity check.
    [Test]
    [Arguments("/scry")]
    [Arguments("/scry/_framework/dotnet.js")]
    [Arguments("/scry/_framework/Scry.Client.dll")]
    [Arguments("/scry/js/scry.js")]
    public async Task ExplorerAssetsRevalidate(string path)
    {
        using var http = new HttpClient();
        using var first = await http.GetAsync($"{BaseUrl}{path}");

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(first.Headers.CacheControl?.NoCache).IsTrue();
        var tag = first.Headers.ETag;
        await Assert.That(tag).IsNotNull();

        using var held = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}{path}");
        held.Headers.IfNoneMatch.Add(tag!);
        using var second = await http.SendAsync(held);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
        await Assert.That(second.Headers.ETag).IsEqualTo(tag);

        using var stale = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}{path}");
        stale.Headers.IfNoneMatch.Add(new("\"stale\""));
        using var third = await http.SendAsync(stale);
        await Assert.That(third.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    // The host page is served under a Content-Security-Policy: its own origin for everything, the .NET
    // runtime's wasm allowance, Monaco's inline styles and blob workers, and the page's two inline
    // scripts by hash. The hashes are checked against the page as served rather than pinned as
    // literals: the server computes them from the same embedded page, so editing a script moves both
    // sides together, and what this pins is that they are what a browser computes over that page.
    // That the policy allows everything the explorer does is what every browser test in this fixture
    // then checks, since a refusal is a console error the fixture fails on.
    [Test]
    public async Task ExplorerServesAContentSecurityPolicy()
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"{BaseUrl}/scry");
        var html = await response.Content.ReadAsStringAsync();
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();

        var hashes = Regex.Matches(html, @"<script(?![^>]*\ssrc\s*=)[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
            .Select(_ => SHA256.HashData(Encoding.UTF8.GetBytes(_.Groups[1].Value.ReplaceLineEndings("\n"))))
            .Select(_ => $"'sha256-{Convert.ToBase64String(_)}'")
            .ToList();

        using (Assert.Multiple())
        {
            await Assert.That(hashes).Count().IsEqualTo(2);
            await Assert.That(policy).IsEqualTo(
                    $"default-src 'self'; script-src 'self' 'wasm-unsafe-eval' {hashes[0]} {hashes[1]}; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:; connect-src 'self'; worker-src 'self' blob:; object-src 'none'; base-uri 'self'; frame-ancestors 'self'; form-action 'none'");
        }
    }

    // A browser folds a 304's headers into the copy it kept, so the policy has to be on the
    // revalidation too — otherwise the cached page keeps running under whatever it was first served
    // with, and a tightened policy would not reach it until the page's bytes happened to change.
    [Test]
    public async Task ExplorerCarriesThePolicyOnARevalidation()
    {
        using var http = new HttpClient();
        using var first = await http.GetAsync($"{BaseUrl}/scry");
        var policy = first.Headers.GetValues("Content-Security-Policy").Single();

        using var held = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/scry");
        held.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await http.SendAsync(held);

        using (Assert.Multiple())
        {
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(second.Headers.GetValues("Content-Security-Policy").Single()).IsEqualTo(policy);
        }
    }

    // The check behind every browser test here: a refusal reaches the console the fixture records. A
    // page that forbids its own inline script says so, and the fixture has to hear it — otherwise a
    // policy tightened past what the explorer needs would fail as a page that quietly never booted.
    [Test]
    public async Task TheFixtureSeesAPolicyRefusal()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(
            "data:text/html,<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'\"><script>document.title = 'ran';</script><p>page</p>");
        await page.WaitForSelectorAsync("p");

        var refused = TakePolicyRefusals();

        using (Assert.Multiple())
        {
            await Assert.That(refused).IsNotEmpty();
            await Assert.That(refused[0]).Contains("inline script");
        }
    }

    // An asset carries no policy of its own: what a page loads is governed by the page's.
    [Test]
    public async Task ExplorerAssetsCarryNoPolicy()
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"{BaseUrl}/scry/js/scry.js");

        await Assert.That(response.Headers.Contains("Content-Security-Policy")).IsFalse();
    }

    // The assets are embedded as Brotli and sent so to a browser that offers it, which one does here
    // because the server is on its own machine. Over plain http to another machine it offers only the
    // other two, and is sent the assets decompressed. Booted both ways, since what has to hold is that
    // the runtime starts and its integrity check passes over either.
    [Test]
    [Arguments(null, "br")]
    [Arguments("gzip, deflate", null)]
    public async Task ExplorerBootsHoweverItsAssetsAreSent(string? offered, string? sent)
    {
        var page = await NewPageAsync();
        if (offered is not null)
        {
            await page.SetExtraHTTPHeadersAsync([new("Accept-Encoding", offered)]);
        }

        var assembly = page.WaitForResponseAsync(_ => _.Url.EndsWith("/scry/_framework/Microsoft.CodeAnalysis.CSharp.dll"));
        await page.GotoAsync($"{BaseUrl}/scry");
        var encoding = await (await assembly).HeaderValueAsync("content-encoding");
        await page.WaitForSelectorAsync("[data-testid='explorer-title']", 90);

        await Assert.That(encoding).IsEqualTo(sent);
    }

    // Verifies the Scry explorer (a separate Blazor WASM app, embedded in and served by the
    // Scry.Server.Explorer package under /scry) boots from the embedded assets in a real browser.
    [Test]
    public async Task ExplorerBoots()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/scry");

        // Allow the WASM runtime to download and boot before asserting the app rendered.
        await page.WaitForSelectorAsync("[data-testid='explorer-title']", 90);
        var title = page.Locator("[data-testid='explorer-title']");
        await Assertions.Expect(title).ToHaveTextAsync("Scry Explorer");

        // The Monaco editor mounts only if the embedded _content/BlazorMonaco assets are served.
        await page.WaitForSelectorAsync(".monaco-editor", 90);

        // The action buttons carry explanatory tooltips.
        var runTooltip = await page.Locator("[data-testid='run']").GetAttributeAsync("title");
        await Assert.That(runTooltip).Contains("Ctrl+Enter");
    }

    // An explorer that cannot start links to a new issue on Scry's repository. The server it is
    // mounted in is not Scry's, so the issue does not name it.
    [Test]
    public async Task ExplorerThatCannotStartLinksToAnIssue()
    {
        var page = await NewPageAsync();
        await page.RouteAsync("**/_framework/blazor.webassembly*.js", _ => _.AbortAsync());
        await page.GotoAsync($"{BaseUrl}/scry");

        var link = await page.WaitForSelectorAsync(".blazor-boot-report", 30);
        var address = await link!.GetAttributeAsync("href");
        await Assert.That(address).StartsWith("https://github.com/WebScry/Scry/issues/new?title=Scry+Explorer+could+not+start");
        await Assert.That(address).DoesNotContain(new Uri(BaseUrl).Host);
    }

    // The page names the scripts the runtime starts with, so they are on the way before Blazor is started,
    // which waits for Monaco. BlazorBoot is held back here, since nothing starts Blazor without it. Each is
    // asked for once: a preload the start could not use would be a second download and not a saving.
    [Test]
    public async Task ExplorerAsksForTheRuntimeBeforeBlazorIsStarted()
    {
        var page = await NewPageAsync();
        var asked = await page.RuntimeRequestsAsync($"{BaseUrl}/scry", "[data-testid='explorer-title']");
        await Assert.That(asked).IsEquivalentTo(PageExtensions.RuntimeScripts);
    }

    // Snapshots the explorer's own rendered markup (the App.razor chrome: heading, action bar, and
    // the conditional result panes) as a regression guard on the page structure. Monaco's editor DOM is
    // non-deterministic (dynamic ids, measure spans), so it is reduced to its host element before the
    // snapshot — leaving exactly the markup the component itself emits.
    [Test]
    public async Task ExplorerShellMarkup()
    {
        var page = await NewPageAsync();
        // data-ready means the fully-initialised shell (enabled buttons, no "Loading schema…") is what
        // gets captured, rather than one still filling in.
        await page.GoToExplorerAsync(BaseUrl);

        var markup = await page.EvaluateAsync<string>(
            """
            () => {
                const app = document.querySelector('#app').cloneNode(true);

                // Monaco fills the editor host with non-deterministic DOM (dynamic ids, measure
                // spans); reduce it to its bare host so the snapshot tracks App.razor, not Monaco.
                const editor = app.querySelector('.scry-editor');
                if (editor) {
                    editor.textContent = '';
                    for (const attribute of [...editor.attributes]) {
                        if (attribute.name !== 'id' && attribute.name !== 'class') {
                            editor.removeAttribute(attribute.name);
                        }
                    }
                    editor.setAttribute('class', 'scry-editor');
                }

                // The schema pane renders the whole model surface, which is the sample's data rather
                // than the shell's markup: leaving it in would reseed this snapshot on every change
                // to Sample.Model. Its own coverage is the schema tests.
                const schema = app.querySelector('[data-testid="schema-pane"]');
                if (schema) {
                    schema.textContent = '';
                }

                return app.innerHTML;
            }
            """);

        await Verify(markup);
    }

    // Regression test for the editor-height bug. Monaco does not size itself: its host element needs
    // an explicit height, or it lays out into a ~0-height box that renders a clipped sliver and
    // silently swallows clicks/keystrokes — you cannot type into it. Asserts the host has a real
    // height and that clicking into the editor and typing actually updates the model.
    [Test]
    public async Task ExplorerEditorAcceptsTyping()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/scry");
        await page.WaitForSelectorAsync(".monaco-editor", 90);

        var height = await page.EvaluateAsync<double>(
            "() => document.querySelector('.scry-editor').getBoundingClientRect().height");
        await Assert.That(height).IsGreaterThan(100).Because("editor host height (the bug rendered it ~0)");

        // Type the way a user does: click into the editor to focus it, then type on the keyboard.
        await page.SetEditorValueAsync("");
        await page.Locator(".monaco-editor").ClickAsync();
        await page.Keyboard.TypeAsync("Query");

        var value = await page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        await Assert.That(value).IsEqualTo("Query").Because("typed text should reach the editor model");
    }

    // Proves Roslyn runs in the browser and completes against the introspected schema: the explorer opens
    // on "Query.Employee.Where(_ => _." with the caret at the end of it, so asking for the dropdown there
    // offers Employee members. Which members are offered is asserted exhaustively, and far faster, by
    // Scry.Explorer.Tests — what this adds is that the same engine answers inside WASM.
    [Test]
    public async Task ExplorerCompletion()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        // Alphabetically first, so it is on screen whatever the virtualized widget scrolled to.
        await Assert.That(await page.SuggestAsync()).Contains("Active");

        // A member further down the list, reached the way a user reaches it: by typing enough of it that
        // the dropdown narrows to it. See SuggestAsync for why the list cannot simply be read whole.
        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.Stat");
        await Assert.That(await page.SuggestAsync()).Contains("Status");
    }

    // Word-based suggestions are off, so the dropdown offers the allow-listed schema or nothing. Monaco's
    // own fallback provider completes from the words already in the editor, which would have the query
    // completing to its own text wherever Roslyn has nothing to say — a list that looks like a schema and
    // is not one. Worth a browser test because the option is a bool crossing into a Monaco that now takes
    // a string enum there: it would stop taking effect silently rather than fail to compile.
    [Test]
    public async Task ExplorerOffersNoWordBasedSuggestions()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("""Query.Employee.Where(_ => _.Name == "Emplo")""");

        // Inside the string literal, just past "Emplo". Roslyn offers nothing there, and "Employee" is in
        // the text a few characters to the left, so anything offered came from the word-based provider.
        await page.EvaluateAsync(
            "() => monaco.editor.getEditors()[0].setPosition({ lineNumber: 1, column: 43 })");
        await page.EvaluateAsync(
            """
            () => {
                const editor = monaco.editor.getEditors()[0];
                editor.focus();
                editor.trigger('test', 'editor.action.triggerSuggest', {});
            }
            """);

        // A negative, so it is asserted after giving the dropdown every chance to appear rather than on
        // the instant the trigger was sent.
        await Task.Delay(2000);

        await Assert.That(await page.SuggestionsAsync()).IsEmpty();
    }

    // Regression guard for the class of failure where a Microsoft.CodeAnalysis (Roslyn) or runtime upgrade
    // breaks the in-browser completion engine at RUNTIME on the mono-wasm interpreter. The in-process Roslyn
    // tests (Scry.Explorer.Tests) run on desktop CoreCLR and stay green even when WASM is broken, so only a
    // real browser can catch this. Roslyn 5.6.0 regressed here: its completion path tripped a fatal
    // StackOverflowException (infinite System.Threading.Volatile.ReadBarrier recursion) that killed the WASM
    // runtime, so completions never rendered — and every other Explorer test failed only as an opaque 90s
    // timeout on a page that never became ready. This test watches the browser console for a fatal exception
    // and fails FAST with a message that names the cause. See the pin note in src/Directory.Packages.props.
    [Test]
    public async Task ExplorerCompletionDoesNotCrashWasmRuntime()
    {
        var page = await NewPageAsync();

        // Blazor logs unhandled .NET exceptions to console.error; the mono runtime prints
        // "FATAL UNHANDLED EXCEPTION" for a stack overflow; a boot-time asset failure aborts with
        // "Failed to start platform". Any of these means the runtime died — not that completion is slow.
        // (The benign PlatformNotSupportedException from Roslyn's persistent-storage probe logs a plain
        // "Unhandled Exception:" without these markers, and is deliberately not treated as fatal.)
        var fatal = new List<string>();
        void Watch(string text)
        {
            foreach (var marker in (string[])["StackOverflowException", "FATAL UNHANDLED EXCEPTION", "Failed to start platform"])
            {
                if (text.Contains(marker, StringComparison.Ordinal))
                {
                    fatal.Add(text);
                    return;
                }
            }
        }

        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                Watch(message.Text);
            }
        };
        page.PageError += (_, error) => Watch(error);

        await page.GotoAsync($"{BaseUrl}/scry");

        // Race the two outcomes so a crash is reported in seconds (with a descriptive message) instead of a
        // blind 90s wait: either the dropdown renders (runtime healthy) or a fatal error is logged. The
        // trigger is re-sent every round rather than once, because the page has to boot far enough to have
        // an editor to send it to — and the crash being watched for can land before it ever does.
        var deadline = DateTime.UtcNow.AddSeconds(90);
        IReadOnlyList<string> items = [];
        while (DateTime.UtcNow < deadline)
        {
            if (fatal.Count > 0)
            {
                Assert.Fail(
                    $"The Scry Explorer WASM runtime crashed during boot/completion: {fatal[0]}\n" +
                    "A Microsoft.CodeAnalysis (Roslyn) or .NET runtime upgrade likely regressed in-browser " +
                    "completion on the mono-wasm interpreter. See the pin note in src/Directory.Packages.props.");
            }

            await page.EvaluateAsync(
                """
                () => {
                    if (typeof monaco === 'undefined') {
                        return;
                    }

                    const editor = monaco.editor.getEditors()[0];
                    if (!editor) {
                        return;
                    }

                    editor.focus();
                    editor.trigger('test', 'editor.action.triggerSuggest', {});
                }
                """);

            // The signal is a member only the schema knows about, rather than merely an open dropdown:
            // what is being proved is that Roslyn answered, and a widget can open without it having.
            items = await page.SuggestionsAsync();
            if (items.Contains("Active"))
            {
                break;
            }

            await Task.Delay(500);
        }

        // The runtime is alive AND completion produced results against the introspected schema.
        await Assert.That(fatal).IsEmpty().Because($"fatal WASM runtime error(s): {string.Join(" || ", fatal)}");
        await Assert.That(items).Contains("Active").Because("in-browser Roslyn completion returned no schema members");
    }

    // Full terminal support: the Scry terminal operators are discoverable via IntelliSense — completing
    // against the queryable itself (not a lambda member) offers ToListAsync/FirstAsync/etc. Each group is
    // asked for behind the prefix a user would have typed to reach it, which is also what keeps the
    // asserted names inside the dozen rows the widget actually renders.
    [Test]
    public async Task ExplorerCompletesTerminals()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.To");
        var items = await page.SuggestAsync();

        await Assert.That(items).Contains("ToListAsync");
        await Assert.That(items).Contains("ToArrayAsync");
        await Assert.That(items).Contains("ToDictionaryAsync");

        await page.SetEditorValueAsync("Query.Employee.First");
        await Assert.That(await page.SuggestAsync()).Contains("FirstAsync");

        await page.SetEditorValueAsync("Query.Employee.Count");
        await Assert.That(await page.SuggestAsync()).Contains("CountAsync");
    }

    // Accepting a suggestion types it where the caret is. The range Monaco replaces is the one the
    // provider handed it, computed from the caret offset rather than from the end of the text, so this is
    // an assertion about our own code and not about Monaco's.
    [Test]
    public async Task ExplorerAcceptsASuggestionAtTheCursor()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.)");

        // The caret goes between the '.' and the ')' — where a member would be typed — rather than at the
        // end of the text, which is what proves the insert follows the cursor.
        await page.EvaluateAsync(
            "() => monaco.editor.getEditors()[0].setPosition({ lineNumber: 1, column: 29 })");

        await page.SuggestAsync();
        // Whichever member the dropdown focused rather than a named one: what is under test is where the
        // text lands, not which suggestion Monaco ranks first.
        var member = await page.FocusedSuggestionAsync();
        await page.AcceptSuggestionAsync();

        var value = await page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        await Assert.That(value).IsEqualTo($"Query.Employee.Where(_ => _.{member})");
    }

    // The completion is the one for the caret rather than for the end of the text — the provider is handed
    // a line/column and has to resolve it to an offset in the whole document. Getting that wrong would put
    // the suggestions for one part of the query in front of a caret sitting in another.
    [Test]
    public async Task ExplorerCompletesAtTheCursorRatherThanTheEndOfTheQuery()
    {
        var page = await SharedExplorerAsync();

        // A finished query on both sides of the caret. At the end of this text an Employee member is not
        // something that can be written at all, so offering one is only possible from the caret's own
        // offset — which is the whole of what is being asserted.
        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.).Select(_ => _.Name)");
        await page.EvaluateAsync(
            "() => monaco.editor.getEditors()[0].setPosition({ lineNumber: 1, column: 29 })");

        await Assert.That(await page.SuggestAsync()).Contains("Active");
    }

    // The same accept onto a partially typed name. The replaced range starts at the word the caret is in,
    // not at the caret, so accepting Active after typing "_.Ac" reads "_.Active" and not "_.AcActive".
    [Test]
    public async Task ExplorerReplacesATypedPrefixWithTheSuggestion()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.Ac)");

        // Caret immediately after the "Ac", which is the prefix the completion has to swallow.
        await page.EvaluateAsync(
            "() => monaco.editor.getEditors()[0].setPosition({ lineNumber: 1, column: 31 })");

        // The prefix narrows the dropdown to the one member, so what Enter accepts is not in doubt.
        await Assert.That(await page.SuggestAsync()).Contains("Active");
        await page.AcceptSuggestionAsync();

        var value = await page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        await Assert.That(value).IsEqualTo("Query.Employee.Where(_ => _.Active)");
    }

    // The SQL pane: the server builds the query and reads its SQL back without executing it. The
    // sample server runs in Development, which is what the preview's own guard defaults to.
    [Test]
    public async Task ExplorerShowsSql()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            Query.Employee
                .Where(_ => _.Active)
                .Select(_ => new { _.Name })
            """);
        await page.Locator("[data-testid='sql-preview']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='sql']", 30);

        var sql = await page.Locator("[data-testid='sql']").InnerTextAsync();

        await Assert.That(sql).Contains("SELECT");
        await Assert.That(sql).Contains("[Employees]");
        // The client's Where reached the SQL, so what is shown is this query rather than the table.
        await Assert.That(sql).Contains("WHERE");
    }

    // A shared link carries the query in the fragment, so it survives a full reload — and a fragment
    // is never sent to the server, which is why the query goes there rather than in the query string.
    [Test]
    public async Task ExplorerSharesAQueryByLink()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        const string query =
            """
            Query.Employee
                .Where(_ => _.Active)
                .Select(_ => new { _.Name })
            """;
        await page.SetEditorValueAsync(query);
        await page.Locator("[data-testid='share']").ClickAsync();

        var shared = await page.EvaluateAsync<string>("() => location.href");
        await Assert.That(shared).Contains("#q=");

        // A fresh load of the shared link, not a fragment change on the running app: a hash-only
        // navigation would leave the editor as it is and prove nothing.
        var opened = await NewPageAsync();
        await opened.GotoAsync(shared);
        await opened.WaitForSelectorAsync(".monaco-editor", 90);
        await opened.WaitForFunctionAsync(
            """
            () =>
                monaco.editor.getEditors().length > 0 &&
                monaco.editor.getEditors()[0].getValue().length > 0
            """,
            timeout: 30_000);

        var restored = await opened.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        await Assert.That(restored).IsEqualTo(query);
    }

    // A shared link is followed once. Left on the address, every reload would follow it again, over
    // whatever was written in the tab since.
    [Test]
    public async Task ExplorerFollowsASharedLinkOnce()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);
        await page.SetEditorValueAsync("Query.Holiday");
        await page.Locator("[data-testid='share']").ClickAsync();

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);
        var followed = await page.EvaluateAsync<string>("() => location.hash");
        await page.SetEditorValueAsync("Query.Employee");
        await Assertions.Expect(page.Locator("[role='tab'][aria-selected='true'] [data-testid='tab']")).ToHaveTextAsync("Employee");

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);

        using (Assert.Multiple())
        {
            await Assert.That(followed).IsEmpty();
            await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Employee");
        }
    }

    // Following a shared link loads the query and nothing more; the opener decides whether to run it.
    // A link is untrusted input — anyone can write one — and a query that ran on open would run as
    // whoever opened it, with that browser's credentials. Pinned on the wire, the panes, and the
    // requests the page made, since any one of them running quietly would be the whole problem.
    [Test]
    public async Task ExplorerOpensASharedLinkWithoutRunningIt()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);
        await page.SetEditorValueAsync("Query.Employee.Select(_ => new { _.Name })");
        await page.Locator("[data-testid='share']").ClickAsync();
        var shared = await page.EvaluateAsync<string>("() => location.href");

        var opened = await NewPageAsync();
        var queries = new ConcurrentBag<string>();
        opened.Request += (_, request) =>
        {
            if (request.Url.Contains("/api/query", StringComparison.Ordinal))
            {
                queries.Add($"{request.Method} {request.Url}");
            }
        };
        await opened.GotoAsync(shared);
        await opened.WaitForSelectorAsync("main[data-ready]", 90);
        await opened.WaitForFunctionAsync(
            """
            () =>
                monaco.editor.getEditors().length > 0 &&
                monaco.editor.getEditors()[0].getValue().length > 0
            """,
            timeout: 30_000);

        var restored = await opened.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        var wire = await opened.Locator("[data-testid='wire']").CountAsync();
        var results = await opened.Locator("[data-testid='result-table']").CountAsync();
        using (Assert.Multiple())
        {
            await Assert.That(restored).StartsWith("Query.Employee");
            await Assert.That(queries).IsEmpty();
            await Assert.That(wire).IsZero();
            await Assert.That(results).IsZero();
        }
    }

    // A link whose fragment is not a query the explorer wrote is ignored rather than surfaced: a URL
    // is untrusted input, and the explorer opens on its sample query instead of on an error.
    [Test]
    public async Task ExplorerIgnoresAMalformedShareLink()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/scry/#q=!!!not-base64!!!");
        await page.WaitForSelectorAsync(".monaco-editor", 90);
        await page.WaitForFunctionAsync(
            """
            () =>
                monaco.editor.getEditors().length > 0 &&
                monaco.editor.getEditors()[0].getValue().length > 0
            """,
            timeout: 30_000);

        var value = await page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");

        await Assert.That(value).StartsWith("Query.Employee.Where");
        await Assert.That(await page.Locator("[data-testid='error']").CountAsync()).IsZero();
    }

    // A flat result exports in all three formats. The download itself is the browser's, so the test
    // intercepts the interop call and asserts the payload the UI produced — all from one run, because
    // a cold WASM+Roslyn boot costs far more than the three clicks it is set up for.
    [Test]
    public async Task ExplorerExportsResults()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.SetEditorValueAsync(
            """
            Query.Employee
                .Where(_ => _.Active)
                .Select(_ => new { _.Name, _.Status })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 30);
        await InterceptDownloadsAsync(page);

        var csv = await ExportAsync(page, "csv");
        await Assert.That(csv.Name).IsEqualTo("scry-result.csv");
        await Assert.That(csv.Text).StartsWith("name,status");
        await Assert.That(csv.Text).Contains("Alice,FullTime");
        // Excel reads a BOM-less UTF-8 CSV as the local codepage; the other two formats do not want one.
        await Assert.That(csv.Bom).IsTrue();

        var json = await ExportAsync(page, "json");
        await Assert.That(json.Name).IsEqualTo("scry-result.json");
        await Assert.That(json.Bom).IsFalse().Because("a leading U+FEFF is not valid JSON");
        using var document = JsonDocument.Parse(json.Text);
        var rows = document.RootElement.EnumerateArray().ToList();
        await Assert.That(rows).IsNotEmpty();
        await Assert.That(rows.Select(_ => _.GetProperty("name").GetString())).Contains("Alice");

        var xml = await ExportAsync(page, "xml");
        await Assert.That(xml.Name).IsEqualTo("scry-result.xml");
        await Assert.That(xml.Bom).IsFalse();
        var results = XDocument.Parse(xml.Text).Root!;
        await Assert.That(results.Name.LocalName).IsEqualTo("results");
        await Assert.That(results.Elements("row").Select(_ => _.Element("name")!.Value)).Contains("Alice");
    }

    // CSV is a grid, so it is offered only for a result that is one. Projecting into a navigation
    // nests an object inside every row: the CSV button goes away, and JSON and XML — which can carry
    // the nesting — stay.
    [Test]
    public async Task ExplorerOffersCsvOnlyForAFlatResult()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.SetEditorValueAsync(
            """
            Query.Employee
                .Where(_ => _.Active)
                .Select(_ => new { _.Name, Department = new { _.Department!.Name } })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 30);

        await Assert.That(await page.Locator("[data-testid='csv']").CountAsync()).IsZero().Because("nested rows are not a grid");
        await Assert.That(await page.Locator("[data-testid='json']").CountAsync()).IsEqualTo(1);
        await Assert.That(await page.Locator("[data-testid='xml']").CountAsync()).IsEqualTo(1);

        await InterceptDownloadsAsync(page);
        var xml = await ExportAsync(page, "xml");

        // The navigation is a child element rather than a flattened column.
        var department = XDocument.Parse(xml.Text).Root!.Elements("row").First().Element("department");
        await Assert.That(department).IsNotNull();
        await Assert.That(department!.Element("name")!.Value).IsNotEmpty();
    }

    /// <summary>
    /// The claim check end to end in a real browser: the query carries no bytes, every row carries
    /// the key, and the fetch link exchanges one for the file. Engineering holds a handbook; Sales
    /// holds a null one, which is a different answer from a refusal and says so without a download.
    /// </summary>
    [Test]
    public async Task ExplorerFetchesAnAttachment()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.SetEditorValueAsync("Query.Department.OrderBy(_ => _.Name)");
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);

        // The attachment is in no projection the client could write, so the column below is the
        // explorer's own offer — built from the key the row does carry.
        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();
        await Assert.That(wire).DoesNotContain("Handbook");

        await InterceptDownloadsAsync(page);
        var links = page.Locator("[data-testid='attachment']");
        await Assertions.Expect(links).ToHaveCountAsync(2);

        // Engineering orders first, and its bytes arrive as the file the browser would have saved —
        // named .txt because the member declared text/plain, not because anything sniffed the bytes.
        await links.Nth(0).ClickAsync();
        await page.WaitForFunctionAsync("() => window.__file !== null", timeout: 30_000);
        await Assert.That(await page.EvaluateAsync<string>("() => window.__file.name")).IsEqualTo("Department-Handbook-1.txt");
        await Assert.That(await page.EvaluateAsync<string>("() => atob(window.__file.base64)")).IsEqualTo("Engineering handbook.");

        // Sales holds none. Reported beside the row rather than as a page error: it is an answer
        // about that row, not a failure of the query.
        await links.Nth(1).ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='attachment-note']")).ToContainTextAsync("empty");
    }

    // Replaces the real file-saving interop with a recorder, so an export can be asserted rather than
    // landing in the browser's downloads directory.
    static Task<JsonElement?> InterceptDownloadsAsync(IPage page) =>
        page.EvaluateAsync(
            """
            () => {
                window.__file = null;
                window.scry.download = (name, text, type, bom) => window.__file = { name, text, type, bom };
                window.scry.downloadBytes = (name, base64, type) => window.__file = { name, base64, type };
            }
            """);

    static async Task<(string Name, string Text, bool Bom)> ExportAsync(IPage page, string format)
    {
        await page.EvaluateAsync("() => window.__file = null");
        await page.Locator($"[data-testid='{format}']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.__file !== null", timeout: 30_000);

        return (
            await page.EvaluateAsync<string>("() => window.__file.name"),
            await page.EvaluateAsync<string>("() => window.__file.text"),
            await page.EvaluateAsync<bool>("() => !!window.__file.bom"));
    }

    // Proves the inline Monaco IntelliSense dropdown is wired to the Roslyn provider.
    [Test]
    public async Task ExplorerInlineSuggestions()
    {
        var page = await SharedExplorerAsync();

        // Place the caret at the end (after "e.") and trigger IntelliSense via Monaco's API.
        await page.EvaluateAsync(
            """
            () => {
                const editor = monaco.editor.getEditors()[0];
                editor.focus();
                const model = editor.getModel();
                editor.setPosition({ lineNumber: 1, column: model.getLineMaxColumn(1) });
                editor.trigger('test', 'editor.action.triggerSuggest', {});
            }
            """);

        await page.WaitForSelectorAsync(".suggest-widget .monaco-list-row", 30);
        var rows = await page.Locator(".suggest-widget .monaco-list-row").AllInnerTextsAsync();
        await Assert.That(rows.Any(_ => _.Contains("Active"))).IsTrue().Because($"suggest rows: {string.Join(" | ", rows)}");
    }

    // What the model's comments say, in the three places the explorer says it: beside a suggestion,
    // under the name a hover shows, and in the schema pane. Worth a browser because each is text
    // handed over to something else to draw, and the hover's is drawn as markdown.
    [Test]
    public async Task ExplorerShowsWhatTheModelsCommentsSay()
    {
        var page = await SharedExplorerAsync();

        // The details beside the list start closed, and stay as they are left: closed again below, since
        // the page is the next test's too.
        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.Acti");
        await page.SuggestAsync();
        await TriggerAsync("toggleSuggestionDetails");
        await Assertions.Expect(page.Locator(".suggest-details")).ToContainTextAsync("False once they have left.");
        await TriggerAsync("toggleSuggestionDetails");
        await TriggerAsync("hideSuggestWidget");

        await page.SetEditorValueAsync("Query.Order.Where(_ => _.Amount > 10)");
        await page.EvaluateAsync(
            "() => monaco.editor.getEditors()[0].setPosition({ lineNumber: 1, column: 28 })");
        await TriggerAsync("editor.action.showHover");
        var hover = page.Locator(".monaco-hover:not(.hidden) .hover-contents");
        await Assertions.Expect(hover.Filter(hasTextString: "OrderQueryModel.Amount")).ToHaveCountAsync(1, timeout: 60_000);
        await Assertions.Expect(hover.Filter(hasTextString: "What the customer paid, tax included.")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape");

        await page.Locator("[data-testid='schema-source']", hasTextString: "Employee").First.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='schema-summary']")).ToHaveTextAsync("Someone who works here, or did.");
        await Assertions.Expect(page.Locator("[data-testid='schema-member'] td[title='False once they have left.']")).ToHaveTextAsync("Active");

        Task TriggerAsync(string action) =>
            page.EvaluateAsync(
                """
                action => {
                    const editor = monaco.editor.getEditors()[0];
                    editor.focus();
                    editor.trigger('test', action, {});
                }
                """,
                action);
    }

    // Proves end-to-end execution: the browser compiles + runs the query, translates it to the wire
    // format, POSTs it to /api/query, and renders the server's result.
    [Test]
    public async Task ExplorerRun()
    {
        var page = await SharedExplorerAsync();

        // Set a complete query, then run it.
        await page.SetEditorValueAsync(
            """
            Query.Employee
            .Where(_ => _.Active)
            .OrderBy(_ => _.Name)
            .Select(_ => new { _.Name, _.Status })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);

        // The wire request is beside the query rather than behind a tab, so it reads without one.
        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();

        // Stage 3: results render as a table too.
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();

        await page.SelectOutputTabAsync("response");
        var result = await page.Locator("[data-testid='result']").InnerTextAsync();

        await Assert.That(wire).Contains("\"root\": \"Employee\"").Or.Contains("\"root\":\"Employee\"");
        await Assert.That(result).Contains("Aaron");
        await Assert.That(result).Contains("Carol");

        await Assert.That(table).Contains("Aaron");
        await Assert.That(table).Contains("FullTime");

        // Stage 3: the executed query is recorded in history. The list renders the multi-line
        // query joined onto one line, so match fragments rather than the contiguous text.
        await page.ShowHistoryAsync();
        await page.WaitForSelectorAsync("[data-testid='history'] li", 10);
        var historyText = await page.Locator("[data-testid='history']").InnerTextAsync();
        await Assert.That(historyText).Contains("Query.Employee");
        await Assert.That(historyText).Contains(".Where(_ => _.Active)");
    }

    // The executor strips a trailing collection terminal — arguments and all — before it compiles, so
    // nothing written inside .ToDictionaryAsync(…) reaches its compiler. Every one of these is squiggled
    // by the editor, and every one of them used to run: a wire request, rows, and an entry in the
    // history, for a query a real client project would not build. Salary is the one that stings — it is
    // [QueryIgnore]d, and the explorer's claim is that what completes is the allow-list.
    [Test]
    [Arguments("Query.Employee.ToDictionaryAsync()", "takes 0 arguments")]
    [Arguments("Query.Employee.ToDictionaryAsync(_ => _.Salary)", "'Salary'")]
    [Arguments("Query.Employee.ToListAsync(totalGarbage, 42)", "'totalGarbage'")]
    public async Task ExplorerRefusesAQueryThatDoesNotCompile(string query, string expected)
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(query);
        await page.Locator("[data-testid='run']").ClickAsync();

        // The refusal names the error rather than grinding to a halt, and reads the same as one raised
        // for code the executor did compile.
        var error = page.Locator("[data-testid='error']");
        await Assertions.Expect(error).ToContainTextAsync(expected, timeout: 60_000);
        await Assertions.Expect(error).ToContainTextAsync("Could not compile the query");

        // And it is total: nothing was translated, sent, or remembered.
        await Assertions.Expect(page.Locator("[data-testid='wire']")).ToHaveCountAsync(0);
        await page.ShowHistoryAsync();
        await Assertions.Expect(page.Locator("[data-testid='history']")).ToHaveCountAsync(0);
    }

    // Show SQL translates the same query through the same executor, so it is refused on the same terms.
    [Test]
    public async Task ExplorerRefusesToShowSqlForAQueryThatDoesNotCompile()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.ToDictionaryAsync()");
        await page.Locator("[data-testid='sql-preview']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='error']"))
            .ToContainTextAsync("takes 0 arguments", timeout: 60_000);
        await Assertions.Expect(page.Locator("[data-testid='sql']")).ToHaveCountAsync(0);
    }

    // A refused run clears the panes rather than leaving the last query's request and response sitting
    // under an error saying this one produced neither.
    [Test]
    public async Task ExplorerClearsThePanesWhenARunIsRefused()
    {
        var page = await SharedExplorerAsync();

        await RunQueryAsync(page, "Query.Employee.OrderBy(_ => _.Name).Select(_ => new { _.Name })", 1);
        await Assertions.Expect(page.Locator("[data-testid='wire']")).ToHaveCountAsync(1);

        await page.SetEditorValueAsync("Query.Employee.ToDictionaryAsync()");
        await page.Locator("[data-testid='run']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='error']"))
            .ToContainTextAsync("takes 0 arguments", timeout: 60_000);
        await Assertions.Expect(page.Locator("[data-testid='wire']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='result']")).ToHaveCountAsync(0);

        // The run that did work is still in the history: a refusal forgets nothing.
        await Assertions.Expect(page.Locator("[data-testid='history'] li")).ToHaveCountAsync(1);
    }

    // The gate is on compiling, not on the editor having last said so: a query that does compile still
    // runs, and the added Roslyn pass does not swallow the run.
    [Test]
    public async Task ExplorerRunsAQueryThatCompiles()
    {
        var page = await SharedExplorerAsync();

        await RunQueryAsync(page, "Query.Employee.ToDictionaryAsync(_ => _.Name)", 1);

        await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);
        await Assert.That(await page.Locator("[data-testid='wire']").InnerTextAsync()).Contains("\"root\"").And.Contains("Employee");
    }

    // The history is the explorer's only state that outlives the tab, so it is the only thing a user can
    // be stuck with. Removing one entry has to take the one aimed at, which is what a list ordered newest
    // first and rendered on text alone makes worth proving.
    [Test]
    public async Task ExplorerForgetsOneHistoryEntry()
    {
        var page = await SharedExplorerAsync();

        await RunQueryAsync(page, "Query.Employee.Where(_ => _.Active).Select(_ => new { _.Name })", 1);
        await RunQueryAsync(page, "Query.Department.OrderBy(_ => _.Name).Select(_ => new { _.Name })", 2);

        // Newest first, so the Employee query is the second entry.
        var entries = page.Locator("[data-testid='history'] li");
        await entries.Nth(1).Locator("[data-testid='history-remove']").ClickAsync();

        await Assertions.Expect(entries).ToHaveCountAsync(1);
        await Assert.That(await entries.InnerTextAsync()).Contains("Query.Department");
        await Assert.That(await StoredHistoryAsync(page)).Contains("Query.Department").And.DoesNotContain("Query.Employee");
    }

    [Test]
    public async Task ExplorerClearsTheHistory()
    {
        var page = await SharedExplorerAsync();

        await RunQueryAsync(page, "Query.Employee.Where(_ => _.Active).Select(_ => new { _.Name })", 1);

        await page.Locator("[data-testid='history-clear']").ClickAsync();

        // The list goes with the last entry, leaving the pane's empty state. The pane's own toolbar
        // stays — it is a pane the rail opens rather than a section that appears with content — so
        // Clear is disabled rather than removed, which is what says there is nothing left to clear.
        await Assertions.Expect(page.Locator("[data-testid='history']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='history-clear']")).ToBeDisabledAsync();
        await Assert.That(await StoredHistoryAsync(page)).IsEqualTo("[]");
    }

    /// <summary>
    /// Runs <paramref name="query"/>, waiting until the history holds <paramref name="expectedEntries"/>.
    /// </summary>
    /// <remarks>
    /// The history taking the query is what marks a run as having finished, and finished *successfully* —
    /// it is written on a 2xx. Waiting on the result table instead would not do for the second run: the
    /// first run's table is still on screen while this one is in flight, so the selector is satisfied
    /// before anything has happened. The long timeout is for the first run on a page, which pays for
    /// Roslyn compiling the snippet in the interpreter.
    /// </remarks>
    static async Task RunQueryAsync(IPage page, string query, int expectedEntries)
    {
        await page.ShowHistoryAsync();
        await page.SetEditorValueAsync(query);
        await page.Locator("[data-testid='run']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='history'] li"))
            .ToHaveCountAsync(expectedEntries, timeout: 60_000);
    }

    // Read out of storage rather than off the rendered list, because the two can disagree: a removal
    // that only dropped the entry from the render looks identical until a reload brings it back.
    static Task<string> StoredHistoryAsync(IPage page) =>
        page.EvaluateAsync<string>("() => localStorage.getItem('scry:queries')");

    // A [BinaryTransfer] member never travels inside the JSON payload: the server diverts it to a raw
    // multipart part and leaves {"$bin":n} behind, which is a response the explorer cannot parse as
    // JSON at all. It reassembles one instead, so a diverted member reads as the base64 the same
    // byte[] would have arrived as without the attribute — the point of the attribute being that the
    // queryable surface does not change.
    [Test]
    public async Task ExplorerRunCarryingBinary()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            Query.Department
                .OrderBy(_ => _.Name)
                .Select(_ => new { _.Name, _.Logo })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();

        // A base64 cell is a scalar, so the result is still a grid and CSV stays on offer. Read before
        // the tab moves, since the exports belong to the result view.
        var csv = await page.Locator("[data-testid='csv']").CountAsync();

        await page.SelectOutputTabAsync("response");
        var result = await page.Locator("[data-testid='result']").InnerTextAsync();

        // Engineering's seeded PNG signature, base64 — the encoding an undiverted byte[] arrives in.
        await Assert.That(table).Contains("iVBORw0KGgo=");
        await Assert.That(result).Contains("iVBORw0KGgo=");
        // Sales has no logo: a null stays inline in the JSON and produces no part at all.
        await Assert.That(result).Contains("null");
        // The response pane shows the reassembled envelope rather than the placeholder or the raw
        // multipart body it arrived as.
        await Assert.That(result).DoesNotContain("$bin");
        await Assert.That(result).DoesNotContain("Content-Type");
        await Assert.That(csv).IsEqualTo(1);
    }

    // Terminal support: a plain LINQ '.ToList()' (the habitual way to ask for all rows) is folded into
    // an enumerate-all list request rather than enumerating synchronously (which would deadlock WASM).
    [Test]
    public async Task ExplorerRunToList()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.ToList()");
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();
        // No Where → all four employees, including the inactive Bob.
        await Assert.That(table).Contains("Aaron");
        await Assert.That(table).Contains("Bob");
    }

    // Terminal support: a scalar terminal (CountAsync) is reflected as a 'count' op in the wire
    // request and rendered as a scalar result.
    [Test]
    public async Task ExplorerRunCount()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            Query.Employee
                .Where(_ => _.Active)
                .CountAsync()
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-scalar']", 60);
        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();
        var scalar = await page.Locator("[data-testid='result-scalar']").InnerTextAsync();

        await Assert.That(wire).Contains("\"count\"");
        // Three active employees (Alice, Aaron, Carol).
        await Assert.That(scalar.Trim()).IsEqualTo("3");
    }

    // Terminal support: a single-element terminal (FirstAsync) is reflected as a 'first' op and
    // rendered as a one-row result.
    [Test]
    public async Task ExplorerRunFirst()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            Query.Employee
                .Where(_ => _.Active)
                .OrderBy(_ => _.Name)
                .Select(_ => new { _.Name, _.Status })
                .FirstAsync()
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();

        await Assert.That(wire).Contains("\"first\"");
        // First active employee alphabetically.
        await Assert.That(table).Contains("Aaron");
    }

    // Variables declared ahead of the query, proved inside WASM rather than only on the desktop host.
    // What the query read from one is in the wire request as the constants it stood for, and the name
    // is nowhere: a variable is captured state, and captured state has never been a thing the wire
    // could carry.
    [Test]
    public async Task ExplorerRunWithVariables()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            var wanted = new[] { "Aaron", "Carol" };
            Query.Employee
                .Where(_ => wanted.Contains(_.Name))
                .Select(_ => new { _.Name })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();

        await Assert.That(wire).Contains("Aaron").And.Contains("Carol").And.DoesNotContain("wanted");
        // Alice is active and was left out, so the set is what narrowed the rows.
        await Assert.That(table).Contains("Aaron").And.Contains("Carol").And.DoesNotContain("Alice");
    }

    // Only a declaration may come ahead of the query. Nothing else there could change the request, so
    // it is refused, by the same banner every other reason a query will not run is reported in.
    [Test]
    public async Task ExplorerRefusesAStatementThatIsNotAVariable()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            """
            Console.WriteLine("hi");
            Query.Employee
            """);
        await page.Locator("[data-testid='run']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='error']"))
            .ToContainTextAsync("Only a variable declaration can come before the query.", timeout: 60_000);
    }

    // Dark mode: the toggle retints Monaco (vs-dark class) + the page (data-theme), and the choice
    // persists across a reload (localStorage + the pre-paint data-theme script + the editor option).
    [Test]
    public async Task ExplorerDarkMode()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/scry");
        await page.WaitForSelectorAsync(".monaco-editor", 90);

        // System → Light → Dark (deterministic regardless of the OS preference).
        var toggle = page.Locator("[data-testid='theme-toggle']");
        await toggle.ClickAsync();
        await toggle.ClickAsync();

        await page.WaitForFunctionAsync(
            "() => document.documentElement.dataset.theme === 'dark'",
            timeout: 10_000);
        await page.WaitForSelectorAsync(".monaco-editor.vs-dark", 10);

        await page.ReloadAsync();
        await page.WaitForSelectorAsync(".monaco-editor", 90);
        var theme = await page.EvaluateAsync<string>("() => document.documentElement.dataset.theme");
        await Assert.That(theme).IsEqualTo("dark").Because("theme should persist across reload");
        await page.WaitForSelectorAsync(".monaco-editor.vs-dark", 10);
    }

    // Boot ordering: the editor must mount even when Blazor finishes booting before Monaco has
    // published window.monaco. Monaco's bundle registers itself synchronously but resolves its chunks
    // asynchronously, so the two boots race — a cold load hides it (the WASM download is far slower and
    // Monaco always wins) and a reload exposes it (every asset is cached, Blazor wins, and the editor
    // component calls monaco.editor.create against an undefined monaco, which BlazorMonaco reports to
    // the console and never retries). That is a race the suite would otherwise sample rather than test,
    // so it is forced here: warm the cache with a normal load, then hold Monaco's chunks back across a
    // reload so Blazor certainly gets there first. index.html defers Blazor.start until the module is
    // required, which is what makes the wait below terminate.
    [Test]
    public async Task ExplorerMountsTheEditorWhenBlazorBootsFirst()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/scry");
        await page.WaitForSelectorAsync(".monaco-editor", 90);

        // The chunks editor.main.js pulls in, which is the part of the load that is asynchronous —
        // loader.js and editor.main.js themselves are plain synchronous script tags, and delaying one
        // of those would only stall the parser and reinstate the ordering this is trying to invert.
        // Matched by shape rather than by name: the chunk filenames carry a content hash.
        await page.RouteAsync(
            url => url.Contains("/monaco-editor/min/vs/") &&
                   url.EndsWith(".js") &&
                   !url.EndsWith("/loader.js") &&
                   !url.Contains("/min/vs/editor/"),
            async route =>
            {
                // Comfortably longer than a warm Blazor boot, so the ordering is decided rather than
                // observed.
                await Task.Delay(15_000);
                await route.ContinueAsync();
            });

        await page.ReloadAsync();
        await page.WaitForSelectorAsync(".monaco-editor", 60);

        // Mounted, not merely present: the editor is only usable if it reached BlazorMonaco's registry.
        var editors = await page.EvaluateAsync<int>("() => monaco.editor.getEditors().length");
        await Assert.That(editors).IsEqualTo(1);
    }

    // The explorer's page asked for by its file name is the page, with its placeholders written in
    // and its policy, not the file it is made from.
    [Test]
    public async Task ExplorerPageByItsFileNameIsThePage()
    {
        var page = await NewPageAsync();
        var response = await page.APIRequest.GetAsync($"{BaseUrl}/scry/index.html");
        var html = await response.TextAsync();

        using (Assert.Multiple())
        {
            await Assert.That(response.Status).IsEqualTo(200);
            await Assert.That(html).DoesNotContain("__SCRY_");
            await Assert.That(response.Headers.ContainsKey("content-security-policy")).IsTrue();
        }
    }

    // A schema that could not be read at boot is read again from the rail, and the explorer is then
    // as one that booted. The references are fetched after the schema at boot, so a refetch is the
    // first to need them.
    [Test]
    public async Task ExplorerRecoversFromAFailedFirstSchemaRead()
    {
        var page = await NewPageAsync();
        var refused = 0;
        await page.RouteAsync(
            "**/introspect",
            async route =>
            {
                if (Interlocked.Increment(ref refused) == 1)
                {
                    await route.FulfillAsync(
                        status: 500,
                        body: "down");
                    return;
                }

                await route.ContinueAsync();
            });

        await page.GotoAsync($"{BaseUrl}/scry");
        await page.WaitForSelectorAsync(".monaco-editor", 90);
        await Assertions.Expect(page.Locator("[data-testid='error']"))
            .ToBeVisibleAsync(timeout: 90_000);

        await page.Locator("[data-testid='rail-refetch']").ClickAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);

        await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);
    }

    // The Ctrl+Enter editor action runs the query without clicking Run.
    [Test]
    public async Task ExplorerRunViaKeyboard()
    {
        var page = await SharedExplorerAsync();

        await page.EvaluateAsync(
            """
            () => {
                const editor = monaco.editor.getEditors()[0];
                editor.setValue('Query.Employee.ToList()');
                editor.focus();
            }
            """);
        await page.Keyboard.PressAsync("Control+Enter");

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();
        await Assert.That(table).Contains("Aaron");
    }

    // Stage 3: invalid code surfaces Roslyn diagnostics as Monaco markers (editor squiggles).
    [Test]
    public async Task ExplorerDiagnostics()
    {
        var page = await SharedExplorerAsync();

        // 'Nope' is not a member of the Employee model → a diagnostic marker should appear.
        await page.SetEditorValueAsync("Query.Employee.Where(_ => _.Nope)");
        // One that names it: an explorer another test has used was put back to the query it opens on,
        // which is unfinished and so has markers of its own.
        await page.WaitForFunctionAsync(
            "() => monaco.editor.getModelMarkers({}).some(_ => _.message.includes('Nope'))",
            timeout: 30_000);
    }

    // The shell. Everything below is about the app frame rather than about the query pipeline: the
    // panes it divides into, the tabs it holds, and what survives a reload.
    //
    // These are grouped by feature rather than split one assertion per test: a linear sequence of
    // assertions against one screen needs no isolation between them. Where a test needs its own page —
    // because it reloads, or clears the stored state, or drags a pane — it has one, which means booting
    // Blazor WebAssembly and the in-browser Roslyn: around nineteen seconds on a CI agent against under
    // four on a developer machine. The rest borrow one that is already open.

    [Test]
    public async Task ExplorerManagesTabs()
    {
        var page = await SharedExplorerAsync();

        var tabs = page.Locator("[data-testid='tab']");

        // A tab takes its name from the source the query reads, which is what distinguishes two of
        // them in practice.
        await page.SetEditorValueAsync("Query.Department.Select(_ => new { _.Name })");
        await Assertions.Expect(tabs.First).ToHaveTextAsync("Department");

        // The close button appears with the second tab: an explorer with no tab has nowhere to type.
        await Assertions.Expect(page.Locator("[data-testid='tab-close']")).ToHaveCountAsync(0);

        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await Assertions.Expect(tabs).ToHaveCountAsync(2);

        // Each tab holds its own query, and switching between them does not carry one into the other.
        await page.SetEditorValueAsync("Query.Order");
        await tabs.First.ClickAsync();
        await Assertions.Expect(tabs.First).ToHaveTextAsync("Department");
        await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Department.Select(_ => new { _.Name })");

        await tabs.Last.ClickAsync();
        await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Order");

        await page.Locator("[data-testid='tab-close']").Last.ClickAsync();
        await Assertions.Expect(tabs).ToHaveCountAsync(1);
    }

    // Tabs and pane sizes are this browser's, so they come back; a response does not, being a fact
    // about a moment rather than about the query. Its own page, because it reloads.
    [Test]
    public async Task ExplorerRestoresItsTabsAcrossAReload()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.SetEditorValueAsync("Query.Department");
        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await page.SetEditorValueAsync("Query.Holiday");

        // Past the persist debounce, which is what actually writes them.
        await page.WaitForFunctionAsync(
            "() => (localStorage.getItem('scry:tabs') ?? '').includes('Query.Holiday')",
            timeout: 10_000);

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);

        await Assertions.Expect(page.Locator("[data-testid='tab']")).ToHaveCountAsync(2);
        await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Holiday");
    }

    // The edit made a moment before a reload is written on the way out rather than lost to the
    // persist window. The tab's title following the text is what proves the shell has the edit; the
    // reload comes straight after, well inside the window.
    [Test]
    public async Task ExplorerKeepsAnEditMadeJustBeforeAReload()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.SetEditorValueAsync("Query.Holiday");
        await Assertions.Expect(page.Locator("[data-testid='tab']").First).ToHaveTextAsync("Holiday");

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);

        await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Holiday");
    }

    // Two explorer windows on one origin share the store. A tab opened in the second appears in the
    // first at its next save, rather than being overwritten by it.
    [Test]
    public async Task ExplorerWindowsShareTheirTabs()
    {
        var context = await NewContextAsync();
        var first = await NewPageInAsync(context);
        await first.GoToExplorerAsync(BaseUrl);
        await first.SetEditorValueAsync("Query.Department");
        await WaitForStoredTabsAsync(first, "Query.Department");

        var second = await NewPageInAsync(context);
        await second.GoToExplorerAsync(BaseUrl);
        await Assertions.Expect(second.Locator("[data-testid='tab']")).ToHaveCountAsync(1);
        await second.Locator("[data-testid='tab-add']").ClickAsync();
        await second.SetEditorValueAsync("Query.Holiday");
        await WaitForStoredTabsAsync(second, "Query.Holiday");

        await first.SetEditorValueAsync("Query.Department.Select(_ => new { _.Name })");

        await Assertions.Expect(first.Locator("[data-testid='tab']")).ToHaveCountAsync(2, timeout: 10_000);
        await WaitForStoredTabsAsync(first, "_.Name");
        await Assert.That(await first.EvaluateAsync<string>("() => localStorage.getItem('scry:tabs')")).Contains("Query.Holiday");
    }

    // Past the persist debounce, which is what actually writes the tabs.
    static Task<IJSHandle> WaitForStoredTabsAsync(IPage page, string fragment) =>
        page.WaitForFunctionAsync(
            "fragment => (localStorage.getItem('scry:tabs') ?? '').includes(fragment)",
            fragment,
            timeout: 10_000);

    // The frame around the query: which pane the rail is showing, the dialogs, and the document-level
    // shortcuts that reach the commands Monaco's own keymap cannot.
    [Test]
    public async Task ExplorerDrivesItsChrome()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        var schema = page.Locator("[data-testid='schema-pane']");
        var history = page.Locator("[data-testid='history-pane']");

        // It opens on the schema, which is the pane worth seeing first.
        await Assertions.Expect(schema).ToHaveCountAsync(1);

        // One pane at a time, and clicking the open one closes it.
        await page.Locator("[data-testid='rail-history']").ClickAsync();
        await Assertions.Expect(history).ToHaveCountAsync(1);
        await Assertions.Expect(schema).ToHaveCountAsync(0);

        await page.Locator("[data-testid='rail-history']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='plugin-pane']")).ToHaveCountAsync(0);

        // The shortcuts reach the same commands. Worth asserting because the failure is silent on
        // both sides: C# serializes a shape JS reads by name, and a mismatch leaves a listener that
        // matches nothing and reports nothing.
        await page.Keyboard.PressAsync("Control+Alt+KeyH");
        await Assertions.Expect(history).ToHaveCountAsync(1);

        await page.Keyboard.PressAsync("Control+Alt+KeyS");
        await Assertions.Expect(schema).ToHaveCountAsync(1);

        // Where the modifiers change the character typed — Option on macOS types "ß" for S, and AltGr
        // on a Polish layout "ś" — the physical key still reaches the command. Dispatched by hand, since
        // the keyboard Playwright drives types the US layout's characters.
        await page.EvaluateAsync("document.dispatchEvent(new KeyboardEvent('keydown', {key: 'ß', code: 'KeyS', ctrlKey: true, altKey: true, bubbles: true}))");
        await Assertions.Expect(page.Locator("[data-testid='plugin-pane']")).ToHaveCountAsync(0);

        await page.EvaluateAsync("document.dispatchEvent(new KeyboardEvent('keydown', {key: 'ś', code: 'KeyS', ctrlKey: true, altKey: true, bubbles: true}))");
        await Assertions.Expect(schema).ToHaveCountAsync(1);

        var settings = page.Locator("[data-testid='settings-dialog']");
        await page.Keyboard.PressAsync("Control+Comma");
        await Assertions.Expect(settings).ToHaveCountAsync(1);

        // Focused on first render, so Escape closes without a click landing inside it first.
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(settings).ToHaveCountAsync(0);

        await page.Locator("[data-testid='rail-settings']").ClickAsync();
        await Assertions.Expect(settings).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(settings).ToHaveCountAsync(0);

        await page.Locator("[data-testid='rail-shortkeys']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='shortkeys-dialog']")).ToContainTextAsync("Ctrl+Enter");
    }

    // The schema pane reads the introspection contract: the sources, each model's members with the
    // flags the contract carries about them, the navigations between them, and the starter query a
    // source offers.
    [Test]
    public async Task ExplorerBrowsesTheSchema()
    {
        var page = await SharedExplorerAsync();

        var type = page.Locator("[data-testid='schema-type']");

        await page.Locator("[data-testid='schema-source']", hasTextString: "Employee").First.ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='schema-type']", 10);

        var members = await type.InnerTextAsync();
        await Assert.That(members).Contains("EmployeeQueryModel");
        await Assert.That(members).Contains("queryable as");

        // The badges are the rest of what the contract says: a key, a navigation, an attachment, and
        // a member marked sensitive.
        await Assert.That(members).Contains("key");
        await Assert.That(members).Contains("nav");
        await Assert.That(members).Contains("attachment");
        await Assert.That(members).Contains("sensitive");

        // [QueryIgnore]d, so it is not in the contract and cannot be here either.
        await Assert.That(members).DoesNotContain("Salary");

        // A navigation is a link, and the stack walks back out of it.
        await page.Locator("[data-testid='schema-type'] .schema-link", hasTextString: "DepartmentQueryModel")
            .First.ClickAsync();
        await Assertions.Expect(type).ToContainTextAsync("DepartmentQueryModel");

        await page.Locator("[data-testid='schema-back']").ClickAsync();
        await Assertions.Expect(type).ToContainTextAsync("EmployeeQueryModel");

        // Search reaches a member of a model other than the one open.
        await page.Locator("[data-testid='schema-search']").FillAsync("Handbook");
        await Assertions.Expect(page.Locator("[data-testid='schema-results']"))
            .ToContainTextAsync("DepartmentQueryModel");
        await page.Locator("[data-testid='schema-search']").FillAsync("");

        // What the pane offers is already in the house style, so formatting it changes nothing.
        await page.Locator("[data-testid='schema-insert']").First.ClickAsync();
        var offered = await EditorValueAsync(page);
        await Assert.That(offered).Contains("Department =");

        await page.Locator("[data-testid='prettify']").ClickAsync();
        await Assert.That(await EditorValueAsync(page)).IsEqualTo(offered);
    }

    // The starter query a source offers has to be one the server will actually run — which is more
    // than "it compiles". Order carries a collection of values, and Department a collection of rows,
    // an attachment and a byte[]; none of those may appear in a projection, and a query naming one
    // reaches the server and comes back "Projection member must reference a scalar value."
    [Test]
    public async Task ExplorerRunsTheQueriesTheSchemaOffers()
    {
        var page = await SharedExplorerAsync();

        foreach (var source in new[] {"Holiday", "Order", "Department"})
        {
            // Back to the source list: the pane is left on whichever type the previous source opened.
            if (await page.Locator("[data-testid='schema-back']").CountAsync() == 1)
            {
                await page.Locator("[data-testid='schema-back']").ClickAsync();
            }

            await page.Locator("[data-testid='schema-source']", hasTextString: source).First.ClickAsync();
            await page.Locator("[data-testid='schema-insert']").First.ClickAsync();

            await Assert.That(await EditorValueAsync(page)).StartsWith($"Query.{source}").Because($"starter query for {source}");

            await page.Locator("[data-testid='run']").ClickAsync();
            await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
            await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);
        }
    }

    // The query builder, end to end: a blank tab started on a source, columns checked, a condition, a
    // sort and a Take added, and the query it wrote run — without a character of it typed. Every step
    // is an edit to the editor's text, so the text is what is asserted.
    [Test]
    public async Task ExplorerBuildsAQueryWithTheBuilder()
    {
        var page = await SharedExplorerAsync();
        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await page.Locator("[data-testid='rail-builder']").ClickAsync();

        await page.Locator("[data-testid='builder-start-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='builder-start']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Employee");

        await page.Locator("[data-testid='builder-column'][data-path='Name']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Employee\n    .Select(_ =>\n        new\n        {\n            _.Name\n        })");

        await page.Locator("[data-testid='builder-column'][data-path='Department']").ClickAsync();
        await page.Locator("[data-testid='builder-add-filter']").ClickAsync();
        await page.Locator("[data-testid='builder-filter']").WaitForAsync();
        await page.Locator("[data-testid='builder-add-sort']").ClickAsync();
        await page.Locator("[data-testid='builder-sort'] [data-testid='builder-member']").SelectOptionAsync("Name");
        await page.Locator("[data-testid='builder-take']").FillAsync("2");
        await page.Locator("[data-testid='builder-take']").PressAsync("Enter");

        await WaitForEditorAsync(
            page,
            """
            Query.Employee
                .Where(_ => _.Active)
                .OrderBy(_ => _.Name)
                .Take(2)
                .Select(_ =>
                    new
                    {
                        _.Name,
                        Department =
                            new
                            {
                                _.Department!.Id,
                                _.Department!.Name
                            }
                    })
            """);

        await page.Locator("[data-testid='run']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='result-table'] tbody tr:not([aria-hidden])"))
            .ToHaveCountAsync(2, timeout: 60_000);
        await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);

        // A builder edit is one step of the editor's undo, so the obvious way back from a click works.
        await page.Locator("[data-testid='builder-filter'] [data-testid='builder-remove']").ClickAsync();
        await page.Locator("[data-testid='builder-filter']")
            .WaitForAsync(
            state: WaitForSelectorState.Detached);
        await page.EvaluateAsync(
            """
            () => {
                const editor = monaco.editor.getEditors()[0];
                editor.focus();
                editor.trigger('test', 'undo', null);
            }
            """);
        await page.Locator("[data-testid='builder-filter']").WaitForAsync();
    }

    // A navigation's caret opens it and no more: its columns are listed unchecked and the query is
    // untouched, so one of them can be picked without first unpicking the rest.
    [Test]
    public async Task ExplorerBuilderOpensANavigationWithoutProjectingIt()
    {
        var page = await SharedExplorerAsync();
        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await page.Locator("[data-testid='rail-builder']").ClickAsync();

        await page.Locator("[data-testid='builder-start-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='builder-start']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Employee");

        await page.Locator("[data-testid='builder-expand'][data-path='Department']").ClickAsync();
        var name = page.Locator("[data-testid='builder-column'][data-path='Department.Name']");
        await Assertions.Expect(name).ToHaveAttributeAsync("aria-checked", "false");
        await Assertions.Expect(page.Locator("[data-testid='builder-column'][data-path='Department']")).ToHaveAttributeAsync("aria-checked", "false");
        await Assertions.Expect(page.Locator("[data-testid='builder-columns'] [aria-checked='true']")).ToHaveCountAsync(0);
        await WaitForEditorAsync(page, "Query.Employee");

        await name.ClickAsync();
        await WaitForEditorAsync(
            page,
            """
            Query.Employee
                .Select(_ =>
                    new
                    {
                        Department =
                            new
                            {
                                _.Department!.Name
                            }
                    })
            """);

        // Closing it hides the columns and leaves the one picked in the query.
        await page.Locator("[data-testid='builder-expand'][data-path='Department']").ClickAsync();
        await Assertions.Expect(name).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='builder-column'][data-path='Department']")).ToHaveAttributeAsync("aria-checked", "true");
    }

    // A navigation opens on the navigations of its own model, so a column can be picked from as deep as
    // they go, with the objects on the way to it made and named. And what it writes, the server answers.
    [Test]
    public async Task ExplorerBuilderProjectsAnObjectInsideAnObject()
    {
        var page = await SharedExplorerAsync();
        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await page.Locator("[data-testid='rail-builder']").ClickAsync();

        await page.Locator("[data-testid='builder-start-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='builder-start']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Employee");

        await page.Locator("[data-testid='builder-expand'][data-path='Manager']").ClickAsync();
        await page.Locator("[data-testid='builder-expand'][data-path='Manager.Department']").ClickAsync();
        await page.Locator("[data-testid='builder-column'][data-path='Manager.Department.Name']").ClickAsync();
        await WaitForEditorAsync(
            page,
            """
            Query.Employee
                .Select(_ =>
                    new
                    {
                        Manager =
                            new
                            {
                                Department =
                                    new
                                    {
                                        _.Manager!.Department!.Name
                                    }
                            }
                    })
            """);

        await Assertions.Expect(page.Locator("[data-testid='builder-column'][data-path='Manager']")).ToHaveAttributeAsync("aria-checked", "true");
        await Assertions.Expect(page.Locator("[data-testid='builder-column'][data-path='Manager.Department']")).ToHaveAttributeAsync("aria-checked", "true");

        await page.Locator("[data-testid='run']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='result-table'] tbody tr:not([aria-hidden])"))
            .ToHaveCountAsync(4, timeout: 60_000);
        await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);

        // The last column taken out takes the objects with it.
        await page.Locator("[data-testid='builder-column'][data-path='Manager.Department.Name']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Employee");
    }

    // The pane is a reading of the editor: what is typed shows up in it, and what it cannot read it
    // says so about and leaves alone, starting anything new in a tab of its own.
    [Test]
    public async Task ExplorerBuilderFollowsTheEditor()
    {
        var page = await SharedExplorerAsync();
        await page.Locator("[data-testid='rail-builder']").ClickAsync();

        await page.SetEditorValueAsync("Query.Department.Where(_ => _.Name.Contains(\"g\")).Select(_ => new { _.Name })");
        await Assertions.Expect(page.Locator("[data-testid='builder-source']")).ToHaveValueAsync("Department");
        await Assertions.Expect(page.Locator("[data-testid='builder-filter'] [data-testid='builder-value']")).ToHaveValueAsync("g");
        await Assertions.Expect(page.Locator("[data-testid='builder-column'][data-path='Name']")).ToHaveAttributeAsync("aria-checked", "true");

        const string grouped = "Query.Employee.GroupBy(_ => _.Status).Select(_ => new { _.Key, Count = _.Count() })";
        await page.SetEditorValueAsync(grouped);
        await Assertions.Expect(page.Locator("[data-testid='builder-notice']")).ToContainTextAsync("GroupBy");

        await page.Locator("[data-testid='builder-start-source']").SelectOptionAsync("Holiday");
        await page.Locator("[data-testid='builder-start']").ClickAsync();
        await WaitForEditorAsync(page, "Query.Holiday");
        await Assertions.Expect(page.Locator("[data-testid='tab']")).ToHaveCountAsync(2);

        // The query the builder could not read is still there, in the tab it was in.
        await page.Locator("[data-testid='tab']").First.ClickAsync();
        await WaitForEditorAsync(page, grouped);
    }

    static Task<IJSHandle> WaitForEditorAsync(IPage page, string expected) =>
        page.WaitForFunctionAsync(
            """
            expected =>
                monaco.editor.getEditors()[0].getValue().replace(/\r\n/g, '\n') === expected
            """,
            expected,
            timeout: 30_000);

    // What the history pane does with what it remembers. One page for both because the expensive half
    // is the two runs that fill it.
    [Test]
    public async Task ExplorerCuratesTheHistory()
    {
        var page = await SharedExplorerAsync();

        await RunQueryAsync(page, "Query.Employee.OrderBy(_ => _.Name).Select(_ => new { _.Name })", 1);
        await RunQueryAsync(page, "Query.Department.OrderBy(_ => _.Name).Select(_ => new { _.Name })", 2);

        var entries = page.Locator("[data-testid='history'] li");

        // The search box matches the query text.
        await page.Locator("[data-testid='history-search']").FillAsync("Department");
        await Assertions.Expect(entries).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-testid='history-item']")).ToContainTextAsync("Query.Department");

        await page.Locator("[data-testid='history-search']").FillAsync("");
        await Assertions.Expect(entries).ToHaveCountAsync(2);

        // A favorite sits outside the cap, so Clear leaves it: losing one is the thing there is no
        // way back from.
        await page.Locator("[data-testid='history-favorite']").First.ClickAsync();
        await page.Locator("[data-testid='history-clear']").ClickAsync();
        await Assertions.Expect(entries).ToHaveCountAsync(1);
    }

    // The status line reports the transport a request took, which is the one thing about the run that
    // has no other surface.
    [Test]
    public async Task ExplorerReportsTheOutcomeAndTheTransport()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync("Query.Employee.Select(_ => new { _.Name })");
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='status-line']", 60);

        var status = await page.Locator("[data-testid='status-line']").InnerTextAsync();
        await Assert.That(status).Contains("200");
        await Assert.That(status).Contains("GET").Or.Contains("POST");
        await Assert.That(status).Contains("rows");
        await Assert.That(status).Contains("ms");
    }

    // The clipboard answers whether a copy landed. Refused — by a stub here, the way a document without
    // focus or a declined permission refuses — the note says so, where before it said "Copied" for text
    // the clipboard did not hold.
    [Test]
    public async Task ExplorerReportsACopyTheClipboardRefused()
    {
        var page = await NewPageAsync();
        await page.AddInitScriptAsync(
            """
            Object.defineProperty(navigator, 'clipboard', {
                value: { writeText: () => Promise.reject(new DOMException('Denied', 'NotAllowedError')) }
            });
            """);
        await page.GoToExplorerAsync(BaseUrl);

        await Assert.That(await page.CopyQueryAsync()).IsEqualTo("copy-failed");
    }

    // And one the clipboard accepted still reports as it did.
    [Test]
    public async Task ExplorerReportsACopyTheClipboardAccepted()
    {
        var page = await NewPageAsync(
            new()
            {
                Permissions = ["clipboard-read", "clipboard-write"]
            });
        await page.GoToExplorerAsync(BaseUrl);

        await Assert.That(await page.CopyQueryAsync()).IsEqualTo("copied");
    }

    // Two runs in flight at once: the later one owns the panes, and the earlier one's response, held
    // back here until the later has answered, is dropped rather than written over it. Before, the
    // panes showed the second query's request over the first query's rows, and both went into the
    // history.
    [Test]
    public async Task ExplorerShowsTheLatestRunWhenAnEarlierOneAnswersLast()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);
        await page.ShowHistoryAsync();

        var release = new TaskCompletionSource();
        var delivered = new TaskCompletionSource();
        var seen = 0;
        await page.RouteAsync(
            "**/api/query**",
            async route =>
            {
                if (Interlocked.Increment(ref seen) != 1)
                {
                    await route.ContinueAsync();
                    return;
                }

                await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
                var response = await route.FetchAsync();
                await route.FulfillAsync(response: response);
                delivered.SetResult();
            });

        await page.SetEditorValueAsync("Query.Department.Select(_ => new { _.Name })");
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.SetEditorValueAsync("Query.Holiday.Select(_ => new { _.Name })");
        await page.Locator("[data-testid='run']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='history'] li"))
            .ToHaveCountAsync(1, timeout: 60_000);
        await Assert.That(await page.Locator("[data-testid='wire']").InnerTextAsync()).Contains("Holiday");

        release.SetResult();
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await page.WaitForTimeoutAsync(1000);

        await Assert.That(await page.Locator("[data-testid='wire']").InnerTextAsync()).Contains("Holiday");
        await Assert.That(await page.Locator("[data-testid='result-table']").InnerTextAsync()).DoesNotContain("Engineering");
        await Assertions.Expect(page.Locator("[data-testid='history'] li")).ToHaveCountAsync(1);
        await Assert.That(await page.Locator("[data-testid='history']").InnerTextAsync()).DoesNotContain("Department");
    }

    // The settings dialog's Clear removes the explorer's own keys and nothing else on the origin — and
    // resets what those keys came from, so a second tab, a dark theme, and the query being edited do
    // not sit in memory waiting for the next save to write them all back. Its own page, because it
    // empties the storage every other test is reading.
    [Test]
    public async Task ExplorerClearsOnlyItsOwnStoredData()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        await page.EvaluateAsync("() => localStorage.setItem('someone-elses-key', 'keep me')");
        await RunQueryAsync(page, "Query.Employee.OrderBy(_ => _.Name).Select(_ => new { _.Name })", 1);
        await page.Locator("[data-testid='tab-add']").ClickAsync();
        await page.SetEditorValueAsync("Query.Department");
        await Assertions.Expect(page.Locator("[data-testid='tab']")).ToHaveCountAsync(2);

        await page.Locator("[data-testid='rail-settings']").ClickAsync();
        await page.Locator("[data-testid='theme-dark']").ClickAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await page.Locator("[data-testid='settings-clear']").ClickAsync();

        await Assert.That(await StoredHistoryAsync(page)).IsNull();
        await Assert.That(await page.EvaluateAsync<string>("() => localStorage.getItem('someone-elses-key')")).IsEqualTo("keep me");

        // The shell is back at its defaults: one tab on the sample, the system theme.
        await Assertions.Expect(page.Locator("[data-testid='tab']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "system");
        await page.WaitForFunctionAsync(
            "() => monaco.editor.getEditors()[0].getValue().startsWith('Query.Employee.Where')",
            timeout: 10_000);

        // And stays there across a reload, which is what the keys being gone is for. Past the persist
        // window first, so a save the clear itself scheduled has already run.
        await page.WaitForTimeoutAsync(1000);
        await page.ReloadAsync();
        await page.WaitForSelectorAsync("main[data-ready]", 90);
        await Assertions.Expect(page.Locator("[data-testid='tab']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "system");
        await Assert.That(await EditorValueAsync(page)).StartsWith("Query.Employee.Where");
    }

    // The drag bars are wired once at boot, and the ratio they produce is persisted. Its own page,
    // because a dragged split is the layout every other test is reading.
    [Test]
    public async Task ExplorerResizesAndRemembersItsPanes()
    {
        var page = await NewPageAsync();
        await page.GoToExplorerAsync(BaseUrl);

        var bar = page.Locator("[data-testid='session-resizer']");
        var box = await bar.BoundingBoxAsync();
        await page.Mouse.MoveAsync(box!.X + 2, box.Y + 20);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(box.X + 200, box.Y + 20, steps: 8);
        await page.Mouse.UpAsync();

        await page.WaitForFunctionAsync(
            "() => localStorage.getItem('scry:sessionFlex') !== null",
            timeout: 10_000);

        var stored = await page.EvaluateAsync<string>("() => localStorage.getItem('scry:sessionFlex')");
        await Assert.That(double.Parse(stored, CultureInfo.InvariantCulture)).IsGreaterThan(0.5);
    }

    // Formatting rewrites the query in the house style: the chain down the page, the projection down
    // the page after it, and a predicate left on the one line it reads as.
    [Test]
    public async Task ExplorerFormatsTheQuery()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            "Query.Employee.Where(_ => _.Active).Select(_ => new { _.Name, _.Status })");
        await page.Locator("[data-testid='prettify']").ClickAsync();

        await Assert.That(await EditorValueAsync(page)).IsEqualTo(
                """
                Query.Employee
                    .Where(_ => _.Active)
                    .Select(_ =>
                        new
                        {
                            _.Name,
                            _.Status
                        })
                """);

        await page.SetEditorValueAsync(
            "Query.Employee.Select(_ => new { _.Name, Department = new { _.Department!.Name } })");
        await page.Locator("[data-testid='prettify']").ClickAsync();

        await Assert.That(await EditorValueAsync(page)).IsEqualTo(
                """
                Query.Employee
                    .Select(_ =>
                        new
                        {
                            _.Name,
                            Department =
                                new
                                {
                                    _.Department!.Name
                                }
                        })
                """);

        // Reported rather than rewritten: a formatter guessing at a half-typed query produces a
        // differently half-typed one.
        await page.SetEditorValueAsync("Query.Employee.Where(_ => ");
        await page.Locator("[data-testid='prettify']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='error']")).ToContainTextAsync("does not parse");
        await Assert.That(await EditorValueAsync(page)).IsEqualTo("Query.Employee.Where(_ => ");
    }

    // A formatted query still has to be one the server runs — the point of the button is the shape,
    // not a rewrite that changes what is asked.
    [Test]
    public async Task ExplorerRunsAFormattedQuery()
    {
        var page = await SharedExplorerAsync();

        await page.SetEditorValueAsync(
            "Query.Employee.Where(_ => _.Active).Select(_ => new { _.Name, Department = new { _.Department!.Name } })");
        await page.Locator("[data-testid='prettify']").ClickAsync();
        await page.Locator("[data-testid='run']").ClickAsync();

        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);
        await Assertions.Expect(page.Locator("[data-testid='error']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='result-table']")).ToContainTextAsync("Engineering");
    }

    static Task<string> EditorValueAsync(IPage page) =>
        page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
}

public sealed class EightAtOnce :
    TUnit.Core.Interfaces.IParallelLimit
{
    public int Limit => 8;
}
