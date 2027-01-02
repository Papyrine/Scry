// The disclosure explorer, driven through a real browser against the real Sample.DisclosureServer:
// answers are asked for as one caller or another, and the record of them is then read as the reviewer.
// What each answer to a question holds is asserted without a browser in Scry.Server.Disclosure.Tests;
// these are what only a browser can say — that the page boots under its policy, that a question is an
// address, that what is on screen is what was recorded.
//
// The tests share one server and so one record, and run side by side. Each asks as callers of its
// own, and asserts about those, so that none of them is counting on what another did or did not do.
[Category("Browser")]
public class DisclosureUiTests :
    DisclosureFixture
{
    // For what waits on the record itself rather than on the page: an erasure takes the lock every
    // writer of the record takes, and a check reads every link. Both are quick, and both are behind
    // whatever else the database is doing — which, with several servers starting at once, can be a lot.
    static LocatorAssertionsToContainTextOptions patient = new()
    {
        Timeout = 30_000
    };

    // A page that cannot start links to a new issue on Scry's repository. The issue is public, so it
    // names neither the server the page is mounted in nor the caller the page's address asks about.
    [Test]
    public async Task APageThatCannotStartLinksToAnIssue()
    {
        var page = await SignedIn(Reviewer);
        await page.RouteAsync("**/_framework/blazor.webassembly*.js", _ => _.AbortAsync());
        await page.GotoAsync($"{BaseUrl}/scry-disclosures/#caller?caller=ann.private");

        var link = await page.WaitForSelectorAsync(".blazor-boot-report", 30);
        var address = await link!.GetAttributeAsync("href");
        await Assert.That(address).StartsWith("https://github.com/WebScry/Scry/issues/new?title=Scry+Disclosures+could+not+start");
        await Assert.That(address).DoesNotContain(new Uri(BaseUrl).Host);
        await Assert.That(address).DoesNotContain("ann.private");
    }

    // The page names the scripts the runtime starts with, so they are on the way before anything has
    // started Blazor, and each is asked for once.
    [Test]
    public async Task TheRuntimeIsAskedForBeforeBlazorIsStarted()
    {
        var page = await SignedIn(Reviewer);
        var asked = await page.RuntimeRequestsAsync($"{BaseUrl}/scry-disclosures/", "[data-testid='title']");
        await Assert.That(asked).IsEquivalentTo(PageExtensions.RuntimeScripts);
    }

    // A view nothing has been asked of says so, and what to type: a form over a blank page was taken
    // for a record with nothing in it. The line goes once there is a question, whether or not it had
    // an answer, and one that had none is met with other words.
    [Test]
    public async Task AViewNothingHasBeenAskedOfSaysSo()
    {
        const string unasked = "Nothing is listed until a question is asked.";
        var page = await SignedIn("nia.unasked");
        await Ask(page, Names);

        // The address the explorer is opened at, with no question in it, is the row view.
        await Become(page, Reviewer);
        await Explore(page, "");
        var row = page.Locator("[data-testid='row-unasked']");
        var none = page.Locator("[data-testid='row-none']");
        await Assertions.Expect(row).ToContainTextAsync(unasked);
        await Assertions.Expect(row).ToContainTextAsync("Type a row's key");
        await Assertions.Expect(none).ToHaveCountAsync(0);

        // A row nobody was sent: an answer, and not the same one.
        await page.Locator("[data-testid='row-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='row-key']").FillAsync("987654");
        await page.Locator("[data-testid='row-ask']").ClickAsync();
        await Answered(page, "row-results");
        await Assertions.Expect(row).ToHaveCountAsync(0);
        await Assertions.Expect(none).ToHaveTextAsync("The record does not say this row was ever sent to anybody.");

        // And a row somebody was.
        await page.Locator("[data-testid='row-key']").FillAsync("1");
        await page.Locator("[data-testid='row-ask']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='row-table']")).ToBeVisibleAsync();
        await Assertions.Expect(row).ToHaveCountAsync(0);

        // The rail starts another question, which nothing has been asked of either.
        await page.Locator("[data-testid='rail-row']").ClickAsync();
        await Assertions.Expect(row).ToContainTextAsync(unasked);

        // With no key to type, the line leads to where one is found.
        await row.Locator("a").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='title']")).ToHaveTextAsync("What a caller received");
        var caller = page.Locator("[data-testid='caller-unasked']");
        await Assertions.Expect(caller).ToContainTextAsync(unasked);
        await Assertions.Expect(caller).ToContainTextAsync("Type a caller's name");
        await Assertions.Expect(page.Locator("[data-testid='events-none']")).ToHaveCountAsync(0);

        await page.Locator("[data-testid='caller-name']").FillAsync("nobody.unasked");
        await page.Locator("[data-testid='caller-ask']").ClickAsync();
        await Answered(page, "events");
        await Assertions.Expect(caller).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='events-none']")).ToContainTextAsync("The record holds no answer sent to nobody.unasked");

        await page.Locator("[data-testid='rail-member']").ClickAsync();
        var member = page.Locator("[data-testid='member-unasked']");
        await Assertions.Expect(member).ToContainTextAsync(unasked);
        await Assertions.Expect(member).ToContainTextAsync("choose a source and one of its members");
        await Assertions.Expect(page.Locator("[data-testid='verdict']")).ToHaveCountAsync(0);

        await page.Locator("[data-testid='member-caller']").FillAsync("nobody.unasked");
        await page.Locator("[data-testid='member-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='member-name']").SelectOptionAsync("Name");
        await page.Locator("[data-testid='member-ask']").ClickAsync();
        await Answered(page, "events");
        await Assertions.Expect(member).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='verdict']")).ToHaveTextAsync("No. The record does not say nobody.unasked was ever sent Employee.Name.");

        // The line's own link, out of the member view, is to the view that names everybody sent a row.
        await page.Locator("[data-testid='rail-member']").ClickAsync();
        await member.Locator("a").ClickAsync();
        await Assertions.Expect(row).ToContainTextAsync(unasked);
    }

    // A link to a question opens that question: the form shows what is being asked, and the answer
    // says who was sent the row, which members went with it, and flags the one the model marks sensitive.
    [Test]
    public async Task ALinkAsksWhoReceivedARow()
    {
        var page = await SignedIn("ann.rows");
        await Assert.That(await Ask(page, Names)).IsEqualTo(200);
        await Assert.That(await Ask(page, Passwords)).IsEqualTo(200);

        await Become(page, Reviewer);
        await Explore(page, "row?source=Employee&key=1");
        await Answered(page, "row-results");

        var sent = page.Locator("[data-testid='row-table'] tbody tr")
            .Filter(
                hasText: "ann.rows");
        await Assertions.Expect(sent).ToHaveCountAsync(2);
        await Assertions.Expect(sent.Locator(".chip.sensitive")).ToHaveTextAsync("Employee.Password");
        await Assertions.Expect(page.Locator("[data-testid='row-heading']")).ToHaveTextAsync("Employee[1]");
        await Assertions.Expect(page.Locator("[data-testid='row-source']")).ToHaveValueAsync("Employee");
        await Assertions.Expect(page.Locator("[data-testid='row-key']")).ToHaveValueAsync("1");
        await Assertions.Expect(page.Locator("[data-testid='reviewer']")).ToHaveTextAsync("Reading as auditor");
        await Assertions.Expect(page.Locator("[data-testid='title']")).ToHaveTextAsync("Who received a row");
    }

    // Asked from the form, a question becomes the page's address — so it can be linked to, and Back
    // returns to the one before it.
    [Test]
    public async Task AQuestionAskedIsAnAddress()
    {
        var page = await SignedIn("ben.address");
        await Ask(page, Names);

        await Become(page, Reviewer);
        await Explore(page, "row");
        await page.Locator("[data-testid='row-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='row-key']").FillAsync("2");
        await page.Locator("[data-testid='row-ask']").ClickAsync();
        await Answered(page, "row-results");

        await Assert.That(new Uri(page.Url).Fragment).IsEqualTo("#row?key=2&source=Employee");
        await Assertions.Expect(page.Locator("[data-testid='row-heading']")).ToHaveTextAsync("Employee[2]");

        // The rail starts another question, and Back takes the page to the one it was asking.
        await page.Locator("[data-testid='rail-caller']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='title']")).ToHaveTextAsync("What a caller received");
        await page.GoBackAsync();
        await Answered(page, "row-results");
        await Assertions.Expect(page.Locator("[data-testid='row-heading']")).ToHaveTextAsync("Employee[2]");
    }

    // Opening an answer shows what it carried — and is recorded: back in the list, the reviewer is
    // now among those who received the row.
    [Test]
    public async Task OpeningAnAnswerShowsWhatItCarriedAndRecordsTheReader()
    {
        var page = await SignedIn("cat.opens");
        await Ask(page, Passwords);

        await Become(page, Reviewer);
        await Explore(page, "row?source=Employee&key=1");
        await Answered(page, "row-results");
        var sent = page.Locator("[data-testid='row-table'] tbody tr")
            .Filter(hasText: "cat.opens");
        await Assertions.Expect(sent).ToHaveCountAsync(1);
        await sent.Locator("[data-testid='open-event']").ClickAsync();
        await Answered(page, "event-view");

        await Assertions.Expect(page.Locator("[data-testid='title']")).ToHaveTextAsync("One answer");
        await Assertions.Expect(page.Locator("[data-testid='event-caller']")).ToHaveTextAsync("cat.opens");
        await Assertions.Expect(page.Locator("[data-testid='event-kind']")).ToHaveTextAsync("List of Employee");
        await Assertions.Expect(page.Locator("[data-testid='event-outcome']")).ToContainTextAsync("Released, with 2 units sent");
        await Assertions.Expect(page.Locator("[data-testid='event-payload']")).ToContainTextAsync("\"name\": \"Alice\"");
        await Assertions.Expect(page.Locator("[data-testid='event-request']")).ToContainTextAsync("\"root\": \"Employee\"");
        await Assertions.Expect(page.Locator("[data-testid='event-fields'] tbody tr")
            .Filter(hasText: "Employee.Password"))
            .ToContainTextAsync("sensitive");
        await Assertions.Expect(page.Locator("[data-testid='event-recorded']")).ToContainTextAsync("auditor is now among those who received its rows");

        // The unit that carried Alice names her row, and the department it was read through.
        var alice = page.Locator("[data-testid='event-units'] tbody tr")
            .Filter(hasText: "\"name\":\"Alice\"");
        await Assertions.Expect(alice.Locator("[data-testid='unit-row']")).ToHaveTextAsync(["Employee[1]", "Department[1]"]);

        // That the answer was opened is in the record before it was shown; the list reads it once
        // the record has moved it on.
        await Host.Settled();
        await page.GoBackAsync();
        await Answered(page, "row-results");
        var shown = page.Locator("[data-testid='row-table'] tbody tr.reviewed")
            .Filter(hasText: "the answer sent to cat.opens");
        await Assertions.Expect(shown).ToHaveCountAsync(1);
        await Assertions.Expect(shown).ToContainTextAsync("auditor, reading the record");
    }

    // What a caller received, asked from the form: every answer sent to them, newest first, with how
    // each ended and none of what any of them carried.
    [Test]
    public async Task WhatACallerReceived()
    {
        var page = await SignedIn("dee.caller");
        await Ask(page, Names);
        await Ask(page, Passwords);
        await Ask(page, Count);

        await Become(page, Reviewer);
        await Explore(page, "caller");
        await page.Locator("[data-testid='caller-name']").FillAsync("dee.caller");
        await page.Locator("[data-testid='caller-ask']").ClickAsync();
        await Answered(page, "events");

        var answers = page.Locator("[data-testid='events-table'] tbody tr");
        await Assertions.Expect(answers).ToHaveCountAsync(3);
        await Assertions.Expect(answers.Nth(0)).ToContainTextAsync("Scalar");
        await Assertions.Expect(answers.Nth(1).Locator(".chip.sensitive")).ToHaveTextAsync("sensitive");
        await Assertions.Expect(answers.Nth(2)).ToContainTextAsync("4 units");
        await Assertions.Expect(page.Locator("[data-testid='events-heading']")).ToHaveTextAsync("Sent to dee.caller");
        await Assertions.Expect(page.Locator("[data-testid='events']")).Not.ToContainTextAsync("Alice");

        // A time is typed one way, the way that reads the same wherever it is read, and is UTC. Typed
        // any other way it is the field that says so, and the question waits.
        var from = page.Locator("[data-testid='caller-from']");
        var ask = page.Locator("[data-testid='caller-ask']");
        await from.FillAsync("01/03/2026");
        await Assertions.Expect(from).ToHaveClassAsync("mistyped");
        await Assertions.Expect(ask).ToBeDisabledAsync();

        // In a range of time nothing was sent in, nothing was sent.
        await from.FillAsync("2031-01-01 00:00");
        await ask.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='events-none']")).ToContainTextAsync("no answer sent to dee.caller in that time");
        await Assert.That(new Uri(page.Url).Fragment).IsEqualTo("#caller?caller=dee.caller&from=2031-01-01T00%3A00%3A00");

        // And in one that covers it, everything was.
        await from.FillAsync("2026-01-01");
        await ask.ClickAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(3);

        // A date alone as the far bound is the whole of that day. The answers were sent on the first of
        // March, by the server's clock: up to the day before finds none, and up to that day finds them
        // all, where the day's first instant would have found none. The address carries the day's last
        // instant, and the field shows the date that meant it.
        var to = page.Locator("[data-testid='caller-to']");
        await to.FillAsync("2026-02-28");
        await ask.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='events-none']")).ToContainTextAsync("no answer sent to dee.caller in that time");
        await to.FillAsync("2026-03-01");
        await ask.ClickAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(3);
        await Assert.That(new Uri(page.Url).Fragment).IsEqualTo("#caller?caller=dee.caller&from=2026-01-01T00%3A00%3A00&to=2026-03-01T23%3A59%3A59.9999999");
        await Assertions.Expect(to).ToHaveValueAsync("2026-03-01");
        await to.FillAsync("");

        // Somebody the record has never heard of was sent nothing, and the page says so.
        await page.Locator("[data-testid='caller-name']").FillAsync("nobody.at.all");
        await ask.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='events-none']")).ToContainTextAsync("no answer sent to nobody.at.all");
    }

    // The same question asked again from its form is asked again: its address does not change, so
    // nothing but the form's asking can say the answer may have.
    [Test]
    public async Task AskingTheSameCallerAgainIsAnsweredAgain()
    {
        var caller = await SignedIn("fay.caller");
        await Ask(caller, Names);

        var page = await SignedIn("fay.reviewer");
        await Become(page, Reviewer);
        await Explore(page, "caller");
        await page.Locator("[data-testid='caller-name']").FillAsync("fay.caller");
        var ask = page.Locator("[data-testid='caller-ask']");
        await ask.ClickAsync();
        await Answered(page, "events");
        var answers = page.Locator("[data-testid='events-table'] tbody tr");
        await Assertions.Expect(answers).ToHaveCountAsync(1);

        await Ask(caller, Count);
        await Host.Settled();
        await ask.ClickAsync();

        await Assertions.Expect(answers).ToHaveCountAsync(2);
    }

    // Whether a caller was ever sent a member: a yes or a no before it is a list. One caller asked
    // for the sensitive member and the other did not.
    [Test]
    public async Task WhetherACallerReceivedAMember()
    {
        var page = await SignedIn("eve.member");
        await Ask(page, Passwords);
        await Become(page, "fay.member");
        await Ask(page, Names);

        await Become(page, Reviewer);
        await Explore(page, "member");
        await page.Locator("[data-testid='member-caller']").FillAsync("eve.member");
        await page.Locator("[data-testid='member-source']").SelectOptionAsync("Employee");
        await page.Locator("[data-testid='member-name']").SelectOptionAsync("Password");
        await page.Locator("[data-testid='member-ask']").ClickAsync();
        await Answered(page, "events");
        await Assertions.Expect(page.Locator("[data-testid='verdict']")).ToContainTextAsync("Yes. eve.member was sent Employee.Password");
        await Assertions.Expect(page.Locator("[data-testid='events-table'] tbody tr")).ToHaveCountAsync(1);

        await page.Locator("[data-testid='member-caller']").FillAsync("fay.member");
        await page.Locator("[data-testid='member-ask']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='verdict']")).ToHaveTextAsync("No. The record does not say fay.member was ever sent Employee.Password.");

        // The member the model marks sensitive is offered as one.
        await Assertions.Expect(
                page.Locator("[data-testid='member-name'] option")
                    .Filter(hasText: "Password"))
            .ToHaveTextAsync("Password (sensitive)");
    }

    // How the record stands: what it holds, that nothing is waiting, that its chain still follows —
    // and who has been reading it, which by now includes whoever is looking.
    [Test]
    public async Task TheRecordSaysHowItStands()
    {
        var page = await SignedIn("gus.status");
        await Ask(page, Names);

        await Become(page, Reviewer);
        await Explore(page, "caller?caller=gus.status");
        await Answered(page, "events");

        // The question just asked is in the record a step behind its answer, and the page that says
        // who has been reading is drawn once.
        await Host.Settled();
        await page.Locator("[data-testid='rail-status']").ClickAsync();
        await Answered(page, "status-view");

        await Assertions.Expect(page.Locator("[data-testid='title']")).ToHaveTextAsync("The record");
        await Assertions.Expect(page.Locator("[data-testid='status-events']")).Not.ToHaveTextAsync("0");
        await Assertions.Expect(
            page.Locator("[data-testid='reviews'] tbody tr")
                .Filter(hasText: "What a caller received")
                .First)
            .ToContainTextAsync("auditor");

        await page.Locator("[data-testid='verify']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='status-check']")).ToContainTextAsync("links, each following from the one before", patient);
    }

    // Erasing a row's content takes the key typed again, and removes what was sent of it while the
    // record of the sending stays. Erasure takes every piece of content the row was ever sent in,
    // whoever it was sent to, so the row here is one no other test is sent: the second department,
    // which nothing else asks for by name and no other query reaches.
    [Test]
    public async Task ErasingARowRemovesWhatWasSentOfIt()
    {
        const string departments =
            """{"version":1,"root":"Department","pipeline":[{"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},{"$type":"select","projection":{"members":["Name"]}}]}""";
        var page = await SignedIn("hal.erase");
        await Ask(page, departments);

        await Become(page, Reviewer);
        await Explore(page, "row?source=Department&key=2");
        await Answered(page, "row-results");
        var sent = page.Locator("[data-testid='row-table'] tbody tr")
            .Filter(hasText: "hal.erase");
        await Assertions.Expect(sent).ToHaveCountAsync(1);

        // Not until the key has been typed again.
        var erase = page.Locator("[data-testid='erase-button']");
        await Assertions.Expect(erase).ToBeDisabledAsync();
        await page.Locator("[data-testid='erase-confirm']").FillAsync("5");
        await erase.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='erase-error']")).ToContainTextAsync("The key typed again is not the key. Nothing was erased.", patient);

        await page.Locator("[data-testid='erase-confirm']").FillAsync("2");
        await erase.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='erase-done']")).ToContainTextAsync("Erased 1 piece of content", patient);

        // That it was sent is still there to be asked about; what it was is gone.
        await Assertions.Expect(sent).ToHaveCountAsync(1);
        await sent.Locator("[data-testid='open-event']").ClickAsync();
        await Answered(page, "event-view");
        var units = page.Locator("[data-testid='event-units'] tbody tr");
        await Assertions.Expect(
            units.Filter(hasText: "Department[2]"))
            .ToContainTextAsync("(erased, was");
        await Assertions.Expect(
            units.Filter(hasText: "Department[1]"))
            .ToContainTextAsync("\"name\":\"Engineering\"");
        await Assertions.Expect(page.Locator("[data-testid='event-payload']")).ToContainTextAsync("\"$erased\": true");
    }

    // An export is a file: its name, and what it holds, are what the page hands the browser to save.
    [Test]
    public async Task AResultIsExportedAsAFile()
    {
        var page = await SignedIn("ivy.export");
        await Ask(page, Names);

        await Become(page, Reviewer);
        await Explore(page, "caller?caller=ivy.export");
        await Answered(page, "events");

        // In place of the click a browser would turn into a save.
        await page.EvaluateAsync(
            """
            () => {
                window.saved = [];
                window.disclosure.save = async (name, blob) =>
                    window.saved.push({
                        name,
                        type: blob.type,
                        text: await blob.text()
                    });
            }
            """);
        await page.Locator("[data-testid='export-csv']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.saved.length === 1");
        await page.Locator("[data-testid='export-json']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.saved.length === 2");

        var csv = await page.EvaluateAsync<JsonElement>("() => window.saved[0]");
        var json = await page.EvaluateAsync<JsonElement>("() => window.saved[1]");
        var lines = csv.GetProperty("text").GetString()!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        using var document = JsonDocument.Parse(json.GetProperty("text").GetString()!);
        using (Assert.Multiple())
        {
            await Assert.That(csv.GetProperty("name").GetString()!).Matches("^disclosures-\\d{8}-\\d{6}\\.csv$");
            await Assert.That(csv.GetProperty("type").GetString()).IsEqualTo("text/csv");
            await Assert.That(lines[0].TrimStart('﻿')).IsEqualTo("When,Caller,Agent,Kind,Source,Event,Outcome,Unit,Released,Rows,Content");
            await Assert.That(lines).Count().IsEqualTo(5);
            await Assert.That(lines.Skip(1).All(_ => _.Contains(",ivy.export,,List,Employee,"))).IsTrue();
            await Assert.That(lines[2]).Contains("Employee[1],\"{\"\"name\"\":\"\"Alice\"\"}\"");
            await Assert.That(json.GetProperty("name").GetString()!).EndsWith(".json");
            await Assert.That(document.RootElement.GetProperty("events")[0].GetProperty("units").GetArrayLength()).IsEqualTo(4);
        }
    }

    // Shut to everybody but the one name the sample lets read the record, and shut as a 404: what a
    // host that never mapped the explorer would answer.
    [Test]
    public async Task TheRecordIsShutToEverybodyButItsReviewer()
    {
        var page = await SignedIn("joe.curious");
        await Ask(page, Names);

        var statuses = await page.EvaluateAsync<int[]>(
            """
            async () => [
                (await fetch('/scry-disclosures/')).status,
                (await fetch('/scry-disclosures/css/app.css')).status,
                (await fetch('/scry-disclosures/api/catalog')).status,
                (await fetch('/scry-disclosures/api/callers', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"caller":"joe.curious"}' })).status
            ]
            """);

        await Assert.That(statuses).IsEquivalentTo([404, 404, 404, 404]);
    }

    // The cookie that names the visitor is secure. A browser takes one over plain http from this
    // machine's own address, so the visitor still has a name, and signing out still takes it away.
    [Test]
    public async Task TheSignInCookieIsSecure()
    {
        var page = await SignedIn("meg.secure");
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("You are meg.secure");
        var cookie = (await page.Context.CookiesAsync()).Single(_ => _.Name == "scry-demo-user");
        await Assert.That(cookie.Secure).IsTrue();

        await page.GotoAsync($"{BaseUrl}/demo/sign-out");
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("You are nobody");
        await Assert.That((await page.Context.CookiesAsync()).Any(_ => _.Name == "scry-demo-user")).IsFalse();
    }

    // The theme the page is given is kept, and is the one the query explorer on the same host reads.
    [Test]
    public async Task TheThemeIsKept()
    {
        var page = await SignedIn(Reviewer);
        await Explore(page, "status");
        await Answered(page, "status-view");

        var toggle = page.Locator("[data-testid='theme-toggle']");
        await toggle.ClickAsync();
        await toggle.ClickAsync();

        await Assert.That(await page.EvaluateAsync<string>("() => document.documentElement.dataset.theme")).IsEqualTo("dark");
        await Assert.That(await page.EvaluateAsync<string>("() => localStorage.getItem('scry-theme')")).IsEqualTo("dark");
        await page.ReloadAsync();
        await Answered(page, "status-view");
        await Assert.That(await page.EvaluateAsync<string>("() => document.documentElement.dataset.theme")).IsEqualTo("dark");
    }

    // A question asked by URL can be asked about again: the second asking is answered 304, with
    // nothing sent, and shows in the record as a confirmation of the first. Opened, it names the same
    // request and carried nothing.
    [Test]
    public async Task BeingToldACopyStillStandsShowsAsAConfirmation()
    {
        const string orders = """{"version":1,"root":"Order","pipeline":[{"$type":"count"}]}""";
        var url = $"/api/query?{QueryUrl.Parameter}={QueryUrl.Encode(Encoding.UTF8.GetBytes(orders))}";
        var page = await SignedIn("kit.again");

        // Asked the way a cache asks, with the tag of the copy it holds, and through the page's own
        // sign-in. Not from the page's script: a script that names a tag of its own is taken by the
        // browser to want a fresh answer, and says so, which is a request this server answers in full.
        var first = await page.APIRequest.GetAsync($"{BaseUrl}{url}");
        var tag = first.Headers["etag"];
        var second = await page.APIRequest.GetAsync(
            $"{BaseUrl}{url}",
            headers: new Dictionary<string, string>
            {
                ["If-None-Match"] = tag
            });
        using (Assert.Multiple())
        {
            await Assert.That(first.Status).IsEqualTo(200);
            await Assert.That(first.Headers["cache-control"]).IsEqualTo("private, no-cache");
            await Assert.That(second.Status).IsEqualTo(304);
        }

        await Become(page, Reviewer);
        await Explore(page, "caller?caller=kit.again");
        await Answered(page, "events");
        var answers = page.Locator("[data-testid='events-table'] tbody tr");
        await Assertions.Expect(answers).ToHaveCountAsync(2);
        await Assertions.Expect(answers.Filter(hasText: "confirmed")).ToHaveCountAsync(1);

        // Newest first, so the confirmation is the first line.
        await answers.First.Locator("[data-testid='open-event']").ClickAsync();
        await Answered(page, "event-view");
        await Assertions.Expect(page.Locator("[data-testid='event-kind']")).ToHaveTextAsync("Scalar of Order, confirmed as what the caller already held");
        await Assertions.Expect(page.Locator("[data-testid='event-outcome']")).ToContainTextAsync("Released, with nothing sent");
        await Assertions.Expect(page.Locator("[data-testid='event-request']")).ToContainTextAsync("\"root\": \"Order\"");
    }

    // The sample leaves a department's logo out of the record. Asked for beside its name, the answer
    // is recorded with a marker in the logo's place, and the answer's page says what the marker is.
    // The first department only: the second is the one the erasure test needs nobody else to be sent.
    [Test]
    public async Task AValueLeftOutIsShownAsLeftOut()
    {
        const string logos =
            """{"version":1,"root":"Department","pipeline":[{"$type":"where","predicate":{"$type":"binary","op":"Equal","left":{"$type":"member","path":"Name"},"right":{"$type":"const","value":"Engineering","tag":"String"}}},{"$type":"select","projection":{"members":["Name","Logo"]}}]}""";
        var page = await SignedIn("max.logos");
        await Assert.That(await Ask(page, logos)).IsEqualTo(200);

        await Become(page, Reviewer);
        await Explore(page, "caller?caller=max.logos");
        await Answered(page, "events");
        await page.Locator("[data-testid='events-table'] tbody tr [data-testid='open-event']").ClickAsync();
        await Answered(page, "event-view");

        await Assertions.Expect(page.Locator("[data-testid='event-left-out']")).ToContainTextAsync("{\"$excluded\":true}: that each was sent is recorded");
        await Assertions.Expect(page.Locator("[data-testid='event-payload']")).ToContainTextAsync("\"logo\": {");
        var units = page.Locator("[data-testid='event-units'] tbody tr");
        await Assertions.Expect(units.First).ToContainTextAsync("(some values left out of the record) {\"name\":");
    }

    // The sample leaves the calendar out of the record. Asking for it is answered, by somebody with
    // a name and by nobody at all, and leaves nothing to be read back.
    [Test]
    public async Task ASourceLeftOutLeavesNothingInTheRecord()
    {
        const string holidays = """{"version":1,"root":"Holiday","pipeline":[{"$type":"select","projection":{"members":["Name","Date"]}}]}""";
        var page = await SignedIn("lou.calendar");
        await Assert.That(await Ask(page, holidays)).IsEqualTo(200);
        await Assert.That(await Ask(page, Names)).IsEqualTo(200);

        await page.GotoAsync($"{BaseUrl}/demo/sign-out");
        await Assert.That(await Ask(page, holidays)).IsEqualTo(200);
        await Assert.That(await Ask(page, Names)).IsEqualTo(500);

        // One answer under the name: the employees. The calendar left none.
        await Become(page, Reviewer);
        await Explore(page, "caller?caller=lou.calendar");
        await Answered(page, "events");
        var answers = page.Locator("[data-testid='events-table'] tbody tr");
        await Assertions.Expect(answers).ToHaveCountAsync(1);
        await Assertions.Expect(answers).ToContainTextAsync(["Employee"]);
    }
}
