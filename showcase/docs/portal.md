# The customer portal

Where a policyholder follows a claim: a second front end, in TypeScript, over the same API the staff app uses. It has no server of its own and nothing was added to the API for it. A customer signs in, and every query the portal sends is answered through the row policies and masks that answer an adjuster, which leave a customer their own claims and nothing of anyone else's. The staff app's sign-in page links to it, and the link opens it as Harriet Lowe in a tab beside the desk.

<img src="/showcase/Brindle.IntegrationTests/Browser/PortalTests.PortalClaims.verified.png" border="1" alt="The portal as a customer: three claims of her own with their status, two policies beneath them, and a button to make a new claim">

It lives in `showcase/brindle-portal`: plain TypeScript and the DOM, built by Vite, with Scry's TypeScript client as its one dependency. There is no framework in it, so that what is on a page is the client and nothing else.


## The contract arrives as a file

The staff app is generated from the model's DLL. A TypeScript build cannot read one, so the portal is generated from a description of the same surface: a JSON file saying what sources, members, commands and capabilities there are. `Brindle.Api`'s build writes it, from the model it has built.

<!-- snippet: brindlePortalDescription -->
<a id='snippet-brindlePortalDescription'></a>
```csproj
<Target Name="WritePortalDescription" AfterTargets="Build">
  <PropertyGroup>
    <ScryDescribe>@(ScryDescribe)</ScryDescribe>
    <PortalModel>$(TargetDir)Brindle.Model.dll</PortalModel>
    <PortalDescription>$(MSBuildThisFileDirectory)..\brindle-portal\scry.description.json</PortalDescription>
    <PortalDescribing>--model &quot;$(PortalModel)&quot; --max-page-size 200 --output &quot;$(PortalDescription)&quot;</PortalDescribing>
  </PropertyGroup>
  <Exec Command="dotnet &quot;$(ScryDescribe)&quot; $(PortalDescribing)" />
</Target>
```
<sup><a href='/showcase/Brindle.Api/Brindle.Api.csproj#L25-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalDescription' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The file is the description a running node gives of itself, byte for byte, and a test holds the two together (`ContractTests.ThePortalIsBuiltFromWhatANodeSaysOfItself`). It is not committed: it is an output of the build, like the DLL it was read from.

Vite turns it into types. The plugin is part of Scry's client, and it writes `src/scry.generated.ts` before anything is compiled and again whenever the description changes under a running dev server.

<!-- snippet: brindlePortalVite -->
<a id='snippet-brindlePortalVite'></a>
```ts
export default defineConfig({
  base: "/portal/",
  plugins: [
    scry({ input: "scry.description.json", output: "src/scry.generated.ts" })
  ],
  server: {
    proxy: {
      "/api": process.env["BRINDLE_GATEWAY"] ?? "http://localhost:5400"
    }
  }
});
```
<sup><a href='/showcase/brindle-portal/vite.config.ts#L12-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalVite' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

From there a member the model does not expose is a compile error in the portal, as it is in the staff app, and one a server hides at runtime is refused by the server whatever was compiled.


## One client

Every page imports one module, which makes the client once.

<!-- snippet: brindlePortalClient -->
<a id='snippet-brindlePortalClient'></a>
```ts
export const scry = createScry<Sources>(schema, {
  transport: httpTransport({ endpoint, fetch: noting(endpoint, send) }),
  onSchemaStale: () => stale.forEach(_ => _())
});

// A claim is lodged while the customer waits, however long the server takes.
export const commands = createCommands<Commands>(scry, { wait: Infinity });
```
<sup><a href='/showcase/brindle-portal/src/client.ts#L57-L65' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The cookies a sign-in sets are the staff app's cookies: both are served from the gateway's origin, so a browser sends them with every request and the portal never sees them. Which of them a request is made with is said by the tab, as [the staff app's tabs say it](security.md#several-people-in-one-browser), so a customer and their adjuster can be open side by side in one browser. The portal says it in the fetch it hands to Scry's client:

<!-- snippet: brindlePortalTab -->
<a id='snippet-brindlePortalTab'></a>
```ts
// Whose tab this is: whoever the address names, `?as=harriet`, and otherwise whoever last signed in.
let tab = new URLSearchParams(location.search).get("as") || null;

const send: typeof fetch = (input, init) => {
  if (tab === null) {
    return fetch(input, init);
  }

  const headers = new Headers(init?.headers);
  headers.set("Brindle-As", encodeURIComponent(tab));
  return fetch(input, { ...init, headers });
};
```
<sup><a href='/showcase/brindle-portal/src/client.ts#L12-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalTab' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`/portal/?as=harriet` opens as her, and a page inside the portal is named by the fragment after it: `/portal/?as=harriet#/claims/12`.

<!-- snippet: brindlePortalTabTest -->
<a id='snippet-brindlePortalTabTest'></a>
```cs
[Test]
public async Task ACustomerAndTheirAdjusterShareABrowser()
{
    var adjuster = await SignedIn("priya");
    var customer = await Beside(adjuster, "portal/?as=harriet");
    await ListLoaded(customer);
    await Assertions.Expect(customer.Locator("[data-testid='who']")).ToHaveTextAsync("Harriet Lowe");

    await adjuster.ReloadAsync();
    await Loaded(adjuster);
    await Assertions.Expect(adjuster.Locator(".persona-button")).ToContainTextAsync("Priya Nair");

    // Her signing out is hers alone, and her tab is then nobody's.
    await customer.Locator("[data-testid='sign-out']").ClickAsync();
    await Assertions.Expect(customer.Locator("[data-testid='customers']")).ToBeVisibleAsync();
    await Assert.That(new Uri(customer.Url).Query).IsEmpty();
    await adjuster.ReloadAsync();
    await Loaded(adjuster);
    await Assertions.Expect(adjuster.Locator(".persona-button")).ToContainTextAsync("Priya Nair");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalTests.cs#L186-L207' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalTabTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Queries

A query is written with the generated sources and ends in the terminal that says what to do with it. This is the list the portal opens with.

<!-- snippet: brindlePortalMyClaims -->
<a id='snippet-brindlePortalMyClaims'></a>
```ts
export const myClaims = (scry: Client) =>
  scry.claim
    .orderByDescending(_ => _.lodgedAt)
    .select(_ => ({
      id: _.id,
      number: _.number,
      status: _.status,
      lossType: _.lossType,
      lossDate: _.lossDate,
      lodgedAt: _.lodgedAt,
      summary: _.summary,
      claimed: _.claimedAmount
    }));
```
<sup><a href='/showcase/brindle-portal/src/queries.ts#L12-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalMyClaims' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Nothing in it says "mine". The source is every claim there is; the server narrows it to its caller's before the filter here is applied. A portal that asked for another customer's claim by its id would be told there is no such claim, which is what a hostile client is told.

A claim's page needs five things, and asks for them in one request. It is sent as an address, so a claim come back to while nothing has been written is a `304`.

<!-- snippet: brindlePortalClaimFile -->
<a id='snippet-brindlePortalClaimFile'></a>
```ts
export async function readClaimFile(scry: Client, id: number, signal?: AbortSignal) {
  const batch = createBatch(scry);
  const claim = batch.add(_ => header(_, id).firstOrDefault());
  const files = batch.add(_ => documents(_, id).toList());
  const paid = batch.add(_ => payments(_, id).toList());
  const work = batch.add(_ => jobs(_, id).toList());
  const now = batch.add(_ => pulse(_, id).firstOrDefault());
  await batch.send(signal);
  return {
    claim: await claim,
    documents: await files,
    payments: await paid,
    jobs: await work,
    pulse: await now
  };
}
```
<sup><a href='/showcase/brindle-portal/src/queries.ts#L141-L158' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalClaimFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`PortalTests.AClaimsPageIsOneRoundTripAndOneHeldQuery` counts what a browser sent to say so.

<!-- snippet: brindlePortalRoundTrips -->
<a id='snippet-brindlePortalRoundTrips'></a>
```cs
[Test]
public async Task AClaimsPageIsOneRoundTripAndOneHeldQuery()
{
    var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
    var page = await Customer("harriet");
    await ListLoaded(page);
    var asked = Asked(page);

    // The page reads itself, and then holds the query that tells it when to read again.
    var held = page.WaitForRequestAsync(new Regex("/subscribe$"));
    await page.Locator("[data-testid='claim']", hasText: "Roof tiles lifted in overnight gale").ClickAsync();
    await FileLoaded(page);
    await held;
    await Assertions.Expect(page).ToHaveURLAsync(new Regex($"#/claims/{roof}$"));

    string[] expected = [$"GET {Routes.Query}/batch", $"POST {Routes.Query}/subscribe"];
    await Assert.That(asked.Order()).IsEquivalentTo(expected);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalTests.cs#L86-L105' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalRoundTrips' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A request written in TypeScript is the request the C# client writes for the same query, byte for byte. The portal's own tests hold every query it makes to a snapshot of those bytes (`test/requests.json`), so a change to one is reviewed as a change to what is asked of the server. Each is asked as its page asks it, over a transport that keeps what it is given and answers nobody:

<!-- snippet: brindlePortalAsked -->
<a id='snippet-brindlePortalAsked'></a>
```ts
const pages: Record<string, (scry: Client, signal: AbortSignal) => Promise<unknown>> = {
  "The claims, held": (scry, signal) => first(myClaims(scry).live({ signal })),
  "The policies": scry => myPolicies(scry).toList(),
  "A claim's page": scry => readClaimFile(scry, 7),
  "A claim, held": (scry, signal) => first(pulse(scry, 7).liveFirstOrDefault({ signal })),
  "The lodge form": scry => readLodgeForm(scry)
};
```
<sup><a href='/showcase/brindle-portal/test/queries.test.ts#L19-L27' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalAsked' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`toRequest()` would be shorter, and leaves out how a query ends. One row, a list and an answer held open are different requests, and a server that answers [nothing but what its clients were recorded asking](contracts.md#a-server-that-answers-nothing-else) tells them apart.


## Pages that stay current

The list is a live query: asked once, and answered again whenever the answer changes.

<!-- snippet: brindlePortalLiveList -->
<a id='snippet-brindlePortalLiveList'></a>
```ts
myClaims(scry)
  .live({ signal })
  .subscribe(
    answer => {
      redraw(claims, ...answer.map(claimLine));
      if (claims.dataset["ready"] === "true") {
        said.textContent = "Your claims have changed.";
      }

      claims.dataset["ready"] = "true";
      if (answer.length === 0) {
        claims.append(h("p", { class: "empty" }, "No claims yet."));
      }
    },
    error => {
      problem.textContent = `Your claims have stopped updating: ${messageOf(error)}`;
    });
```
<sup><a href='/showcase/brindle-portal/src/pages/claims.ts#L28-L46' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLiveList' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A claim's page holds a smaller one, a row of counts, and reads its batch again when that row is not what is on screen.

<!-- snippet: brindlePortalPulse -->
<a id='snippet-brindlePortalPulse'></a>
```ts
export const pulse = (scry: Client, id: number) =>
  scry.claim
    .where(_ => eq(_.id, id))
    .select(_ => ({
      status: _.status,
      handler: _.adjuster.name,
      documents: _.documents.count(),
      payments: _.payments.count(),
      issued: _.payments.count(payment => eq(payment.status, "Issued")),
      jobs: _.jobs.count(),
      booked: _.jobs.count(job => eq(job.status, "Booked")),
      finished: _.jobs.count(job => eq(job.status, "Completed"))
    }));
```
<sup><a href='/showcase/brindle-portal/src/queries.ts#L122-L136' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalPulse' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindlePortalLiveClaim -->
<a id='snippet-brindlePortalLiveClaim'></a>
```ts
const watch = () => pulse(scry, id)
  .liveFirstOrDefault({ signal })
  .subscribe(
    now => {
      if (!writing &&
          onScreen !== null &&
          JSON.stringify(now) !== onScreen) {
        void read();
      }
    },
    error => {
      problem.textContent = `This page has stopped updating: ${messageOf(error)}`;
    });
```
<sup><a href='/showcase/brindle-portal/src/pages/claim.ts#L216-L230' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLiveClaim' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page reads first and holds the query second, and compares the held query's first answer with what it read. Taking the first answer as read would lose anything written between the two.

In TypeScript a live query is server-sent events over `fetch`; the hub the staff app uses is a .NET client's. A customer has one or two pages open, not a desk's worth, so the six connections a browser allows an origin are not short.

`PortalJourneyTests.WhatTheDeskDoesReachesTheCustomersOpenPages` has an adjuster write to a claim while its customer has it open, and waits for the customer's page to change without being touched.

<!-- snippet: brindlePortalLiveTest -->
<a id='snippet-brindlePortalLiveTest'></a>
```cs
[Test]
[DependsOn(nameof(WhatSomebodyIsTypingOutlastsTheDeskMovingTheirClaimOn))]
public async Task WhatTheDeskDoesReachesTheCustomersOpenPages()
{
    var roof = await Claim("Roof tiles lifted in overnight gale", 4800);

    // Two windows: her list of claims, and the claim itself.
    var list = await Customer("harriet");
    await ListLoaded(list);
    var file = await Customer("harriet", $"#/claims/{roof}");
    await FileLoaded(file);
    var row = list.Locator("[data-testid='claim']", hasText: "Roof tiles lifted in overnight gale");
    await Assertions.Expect(row.Locator("[data-testid='status']")).ToHaveTextAsync("Being assessed");

    // Her adjuster, at the desk, closes the claim.
    var adjuster = await Writing.As("priya");
    var sent = await adjuster.Query.Commands.WithdrawClaim(
        new()
        {
            Id = roof,
            Reason = "Customer rang: the landlord is paying."
        });
    await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Completed);

    // Nothing was pressed in either window.
    await Assertions.Expect(row.Locator("[data-testid='status']")).ToHaveTextAsync("Withdrawn", timeout: slow);
    await Assertions.Expect(file.Locator("[data-testid='status']")).ToHaveTextAsync("Withdrawn", timeout: slow);
    await Assertions.Expect(file.Locator("[data-testid='tracker'] li")).ToHaveCountAsync(2);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalJourneyTests.cs#L124-L154' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLiveTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Files

A document's preview is a small picture carried in the row, as bytes, and drawn from a `data:` address. Its file is an attachment: the row carries a handle, and nothing of the file is sent until the handle is opened.

<!-- snippet: brindlePortalDocuments -->
<a id='snippet-brindlePortalDocuments'></a>
```ts
const documents = (scry: Client, id: number) =>
  scry.claimDocument
    .where(_ => eq(_.claimId, id))
    .orderBy(_ => _.uploadedAt)
    .select(_ => ({
      id: _.id,
      fileName: _.fileName,
      kind: _.kind,
      contentType: _.contentType,
      size: _.size,
      uploadedAt: _.uploadedAt,
      thumbnail: _.thumbnail,
      content: _.content
    }));
```
<sup><a href='/showcase/brindle-portal/src/queries.ts#L74-L89' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalDocuments' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindlePortalDownload -->
<a id='snippet-brindlePortalDownload'></a>
```ts
async function download(file: Document, button: HTMLButtonElement): Promise<void> {
  button.disabled = true;
  try {
    const content = await file.content.open({ signal });
    if (content === null) {
      problem.textContent = `${file.fileName} has no content.`;
      return;
    }

    const bytes = await content.bytes();
    const address = URL.createObjectURL(new Blob([bytes as Uint8Array<ArrayBuffer>], { type: file.contentType }));
    const link = h("a", { href: address });
    link.download = file.fileName;
    document.body.append(link);
    link.click();
    link.remove();

    // Once the browser has had its turn to start saving it.
    setTimeout(() => URL.revokeObjectURL(address), 10_000);
    button.dataset["fetched"] = String(bytes.length);
  } catch (error) {
    problem.textContent = `${file.fileName} could not be fetched: ${messageOf(error)}`;
  } finally {
    button.disabled = false;
    recover(button);
  }
}
```
<sup><a href='/showcase/brindle-portal/src/pages/claim.ts#L122-L150' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalDownload' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Opening it is a request of its own, and the server asks its attachment policy again when it arrives. An assessor's report on a claim is a document the customer's rows do not include, so there is no handle to open.

<!-- snippet: brindlePortalDownloadTest -->
<a id='snippet-brindlePortalDownloadTest'></a>
```cs
[Test]
public async Task AFileIsFetchedWhenItIsAskedFor()
{
    var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
    var page = await Customer("harriet", $"#/claims/{roof}");
    await FileLoaded(page);
    var asked = Asked(page);

    var photo = page.Locator("[data-testid='file']").First;
    var saving = page.WaitForDownloadAsync();
    await photo.Locator("[data-testid='download']").ClickAsync();
    await Assertions.Expect(photo.Locator("[data-testid='download']")).ToHaveAttributeAsync("data-fetched", new Regex(@"^\d+$"));
    var download = await saving;

    // The bytes came in a request of their own, and are the file the row said it was.
    await Assert.That(download.SuggestedFilename).IsEqualTo(await photo.GetAttributeAsync("data-name"));
    await Assert.That(asked).Contains($"POST {Routes.Query}/attachment");
    var fetched = await photo.Locator("[data-testid='download']").GetAttributeAsync("data-fetched");
    await Assert.That(int.Parse(fetched!, CultureInfo.InvariantCulture)).IsGreaterThan(0);
    await Assert.That(new FileInfo(await download.PathAsync()).Length).IsEqualTo(long.Parse(fetched!, CultureInfo.InvariantCulture));
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalTests.cs#L120-L142' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalDownloadTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Making a claim

A new claim is a command, `LodgeClaim`, the one an adjuster sends when a customer telephones. The form sends what was typed and shows what comes back.

<!-- snippet: brindlePortalLodge -->
<a id='snippet-brindlePortalLodge'></a>
```ts
async function lodge(): Promise<void> {
  clear();
  if (lossDate.value === "") {
    show([{ message: "Say when it happened.", member: "lossDate" }], "");
    return;
  }

  send.disabled = true;
  const rows = [...lines.querySelectorAll<HTMLElement>(".line")];
  try {
    const outcome = await commands.send.lodgeClaim({
      policyNumber: policy.value,
      regionId: Number(region.value),
      lossType: lossType.value as LossType,
      lossDate: lossDate.value,
      summary: summary.value,
      items: rows.map(_ => _.querySelector<HTMLInputElement>("[name=item]")!.value),
      amounts: rows.map(_ => amount(_.querySelector<HTMLInputElement>("[name=amount]")!.value))
    });
    if (outcome.status === "Completed") {
      // The handler's answer: the new claim's key, which is its page's address.
      location.hash = `#/claims/${outcome.result.id}`;
      return;
    }

    show(outcome.status === "Failed" ? outcome.errors : [], outcome.status === "Pending" ? "" : outcome.error);
  } catch (error) {
    // Refused before it ran: not this customer's policy, say. Nothing was written.
    problem.textContent = messageOf(error);
  }

  send.disabled = false;
  recover(send);
}
```
<sup><a href='/showcase/brindle-portal/src/pages/lodge.ts#L89-L124' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLodge' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A refusal names the member each error belongs to, and for a list the item, so the form can put each under the field it is about.

<!-- snippet: brindlePortalErrors -->
<a id='snippet-brindlePortalErrors'></a>
```ts
function show(errors: readonly OutcomeError[], whole: string): void {
  const general: string[] = [];
  for (const error of errors) {
    const slot = place(error);
    if (slot === null) {
      general.push(error.message);
    } else {
      // A line can be wrong twice: what it is, and what it cost.
      slot.textContent = [slot.textContent, error.message].filter(_ => _ !== "").join(" ");
      const box = slot.parentElement!.querySelector(error.member === "amounts" ? "[name=amount]" : "input, select");
      if (box !== null) {
        markWrong(box, slot);
      }
    }
  }

  if (errors.length === 0) {
    general.push(whole);
  }

  problem.textContent = general.join(" ");
  form.querySelector<HTMLElement>("[aria-invalid]")?.focus();
}

function place(error: OutcomeError): Element | null {
  if (error.member === undefined) {
    return null;
  }

  if (error.index !== undefined &&
      (error.member === "items" || error.member === "amounts")) {
    return lines.children[error.index]?.querySelector(".field-error") ?? null;
  }

  const member = error.member === "amounts" ? "items" : error.member;
  return form.querySelector(`[data-member="${member}"] > .field-error`);
}
```
<sup><a href='/showcase/brindle-portal/src/pages/lodge.ts#L129-L167' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalErrors' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<img src="/showcase/Brindle.IntegrationTests/Browser/PortalJourneyTests.PortalClaimRefused.verified.png" border="1" alt="The form for a new claim, refused: a message under the date, which is in the future, and one under the second item claimed for, which has no amount">

The checks are the server's. The policy says whose policy a customer may claim on, the validator says what is wrong with the form, and a customer who posts the command by hand meets both. The one thing the form checks for itself is an empty date, which the client cannot write into a request at all.

<!-- snippet: brindlePortalLodgeTest -->
<a id='snippet-brindlePortalLodgeTest'></a>
```cs
[Test]
public async Task PortalClaimRefused()
{
    var page = await Customer("harriet", "#/new");
    await page.Locator("[data-testid='lodge-form'][data-ready='true']").WaitForAsync(timeout: slow);
    ExpectARefusedCommand();

    // A loss next week, and a line that says neither what it is nor what it cost.
    await page.Locator("#lossDate").FillAsync("2026-06-08");
    await page.Locator("#summary").FillAsync("Garden shed broken into overnight");
    await page.Locator("[data-testid='send']").ClickAsync();

    // Each thing wrong is beside what it is about, in the server's words: the form has no
    // rules of its own to have said them with.
    await Assertions.Expect(page.Locator("[data-member='lossDate'] .field-error")).ToContainTextAsync("The loss cannot be in the future.");
    await Assertions.Expect(page.Locator("[data-testid='line'] .field-error")).ToContainTextAsync("Say what this is.");
    await Assertions.Expect(page.Locator("[data-testid='line'] .field-error")).ToContainTextAsync("An amount is more than nothing.");

    // And each box is tied to what was said of it, with whoever sent the form put in the first.
    await Assertions.Expect(page.Locator("#lossDate")).ToBeFocusedAsync();
    await Assertions.Expect(page.Locator("#lossDate")).ToHaveAccessibleDescriptionAsync("The loss cannot be in the future.");
    await Assertions.Expect(page.Locator("[data-testid='line'] [name='amount']")).ToHaveAttributeAsync("aria-invalid", "true");

    await Verify(await Capture(page, whole: true), "png");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalJourneyTests.cs#L16-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLodgeTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Withdrawing one

Whether a claim can be withdrawn is a member of the claim, `canWithdrawClaim`, and where it cannot the reason is another, `whyNotWithdrawClaim`. The page asks for both with the rest of the header, shows the form or the reason, and never works either out.

<!-- snippet: brindlePortalWithdraw -->
<a id='snippet-brindlePortalWithdraw'></a>
```ts
async function withdraw(): Promise<void> {
  wrong.textContent = "";
  unmark(reason);
  send.disabled = true;
  writing = true;
  try {
    const outcome = await commands.send.withdrawClaim({ id: claim.id, reason: reason.value });
    if (outcome.status === "Failed") {
      // A reason too short is an error about one member; a claim closed a moment ago is the
      // policy's refusal. Either way the words are the server's.
      const about = outcome.errors.find(_ => _.member === "reason");
      wrong.textContent = about?.message ?? outcome.error;
      send.disabled = false;
      if (about !== undefined) {
        markWrong(reason, wrong);
        reason.focus();
      }
    }
  } catch (error) {
    wrong.textContent = messageOf(error);
    send.disabled = false;
  } finally {
    writing = false;
  }

  // Read again only where something was written: a form that was refused keeps what was typed
  // into it, and the server's words beside it.
  if (send.disabled) {
    await read();
    arrive(body);
  } else {
    recover(send);
  }
}
```
<sup><a href='/showcase/brindle-portal/src/pages/claim.ts#L174-L209' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalWithdraw' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

During [the month-end freeze](commands.md) the portal says so across the top and takes no claims: `commands.readOnly` carries the desk's reason, and the page reads it again when capabilities change.


## A new contract under an open page

Every answer carries the stamp of the contract it was answered from. A page built from an older one keeps working, and is told.

<!-- snippet: brindlePortalStale -->
<a id='snippet-brindlePortalStale'></a>
```ts
onStale(() => {
  banners.append(
    h("div", { class: "banner calm", test: "stale", role: "alert" },
      "This page was updated while it was open. ",
      h("button", { class: "link", type: "button", click: () => location.reload() }, "Load the new one")));
});
```
<sup><a href='/showcase/brindle-portal/src/main.ts#L147-L154' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalStale' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindlePortalStaleTest -->
<a id='snippet-brindlePortalStaleTest'></a>
```cs
[Test]
public async Task APageBuiltAgainstAnOlderModelOffersToLoadTheNewOne()
{
    var page = await Portal();

    // Every answer to a query sent as a URL, saying it came from a server on another model.
    await page.RouteAsync(
        new Regex($@"{Regex.Escape(Routes.Query)}(/batch)?\?q="),
        async route =>
        {
            var response = await route.FetchAsync();
            var headers = response.Headers.ToDictionary(_ => _.Key, _ => _.Value);
            headers["scry-schema-stamp"] = "AnotherModel0000";
            await route.FulfillAsync(response: response, headers: headers);
        });

    await page.Locator("[data-testid='customer'][data-login='harriet']").ClickAsync();
    await ListLoaded(page);

    // The answers were read all the same: an older page keeps working, and says it is older.
    await Assertions.Expect(page.Locator("[data-testid='stale']")).ToContainTextAsync("Load the new one");
    await Assertions.Expect(page.Locator("[data-testid='policy']")).ToHaveCountAsync(2);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/PortalTests.cs#L209-L233' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalStaleTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The Lens

The portal has the Lens too, lighter than the staff app's: a button in the top bar, or `?lens=1`, lists every request the page has sent with what Scry feature each is.

<img src="/showcase/Brindle.IntegrationTests/Browser/PortalTests.PortalClaimWithTheLensOn.verified.png" border="1" alt="A claim's page in the portal with the Lens open down the side, listing the batch that read the page and the query held open after it, each with the request that was sent">

It is a wrapper round `fetch`, handed to the client's transport, that notes what passes. Nothing is added to a request to make it possible.

<!-- snippet: brindlePortalLensFetch -->
<a id='snippet-brindlePortalLensFetch'></a>
```ts
export function noting(endpoint: string, send: typeof fetch): typeof fetch {
  return async (input, init) => {
    let body = "";
    if (typeof init?.body === "string") {
      body = init.body;
    }

    const method = init?.method ?? "GET";
    const url = String(input instanceof Request ? input.url : input);
    const exchange = describe(endpoint, method, url, body);
    exchanges.push(exchange);
    changed();

    // What an address carries takes a moment to read. The request is not held up for it: it has its
    // place in the list, and says what it asked once that is known.
    if (method === "GET") {
      void carried(url).then(json => {
        const { title, detail } = describe(endpoint, method, url, json);
        Object.assign(exchange, { title, detail });
        changed();
      });
    }

    try {
      const response = await send(input, init);
      exchange.status = String(response.status);
      return response;
    } catch (error) {
      exchange.status = "ended";
      throw error;
    } finally {
      changed();
    }
  };
}
```
<sup><a href='/showcase/brindle-portal/src/lens.ts#L143-L179' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalLensFetch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Where it is served from

The gateway serves the built portal under `/portal`, from the folder `Gateway:Portal` names, beside the staff app and under the same content policy: no inline script and no inline style.

<!-- snippet: brindleGatewayPortal -->
<a id='snippet-brindleGatewayPortal'></a>
```cs
public static void UsePortal(this WebApplication app)
{
    if (Folder(app) is not { } folder)
    {
        return;
    }

    var files = new PhysicalFileProvider(folder);
    app.UseStaticFiles(
        new StaticFileOptions
        {
            FileProvider = files,
            RequestPath = Prefix,
            OnPrepareResponse = context =>
            {
                // A built file has a hash of its contents in its name, so it never changes.
                if (context.Context.Request.Path.StartsWithSegments(Prefix + "/assets"))
                {
                    context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                }
            }
        });

    // The page itself, asked for every time since it is what names the files above. Written as
    // middleware and not as an endpoint: routing takes /portal and /portal/ for one address, and
    // the page's own links are relative to the second.
    var index = files.GetFileInfo("index.html");
    app.Use(
        (context, next) =>
        {
            if (!HttpMethods.IsGet(context.Request.Method))
            {
                return next(context);
            }

            switch (context.Request.Path.Value)
            {
                case Prefix:
                    context.Response.Redirect(Prefix + "/");
                    return Task.CompletedTask;
                case Prefix + "/":
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.Headers.CacheControl = "no-cache";
                    return context.Response.SendFileAsync(index);
                default:
                    return next(context);
            }
        });
}
```
<sup><a href='/showcase/Brindle.Gateway/Portal.cs#L17-L67' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleGatewayPortal' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A gateway given no folder, or one with no build in it, logs that and serves no portal. Nothing else changes.


## Building and running it

The portal is the one part of Brindle that needs Node (23.6 or later).

| To | Run |
| --- | --- |
| Build it once, for the gateway to serve | `npm ci` and `npm run build` in `showcase/brindle-portal`, after `dotnet build showcase/Showcase_Brindle.slnx` has written the description |
| Work on it | `npm run dev` there, with [the whole app running](scenario-run-locally.md). Vite serves the portal and passes `/api` to the gateway on 5400 |
| Check it | `npm run check`: the model generated, the compiler over every page, and the tests |

The integration tests build it themselves.

<!-- snippet: brindlePortalBuild -->
<a id='snippet-brindlePortalBuild'></a>
```csproj
<Target Name="BuildPortal"
        AfterTargets="Build"
        Condition="'$(BrindlePortal)' != 'false'"
        Inputs="@(PortalInput)"
        Outputs="$(PortalDirectory)dist\index.html">
  <Exec Command="npm ci" WorkingDirectory="$(PortalDirectory)" Condition="!Exists('$(PortalDirectory)node_modules')" />
  <Exec Command="npm run build" WorkingDirectory="$(PortalDirectory)" />
  <Touch Files="$(PortalDirectory)dist\index.html" />
</Target>
```
<sup><a href='/showcase/Brindle.IntegrationTests/Brindle.IntegrationTests.csproj#L51-L61' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalBuild' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`-p:BrindlePortal=false` leaves that step out, and the portal's browser tests are then skipped on a developer's machine. On CI a portal that was not built fails them.

A browser test signs a customer in through the portal's own page, and waits for the page to say it has drawn.

<!-- snippet: brindlePortalBrowserPage -->
<a id='snippet-brindlePortalBrowserPage'></a>
```cs
protected async Task<IPage> Customer(string login, string path = "")
{
    var page = await Portal(path);
    await page.Locator($"[data-testid='customer'][data-login='{login}']").ClickAsync();
    await page.Locator("[data-testid='who']").WaitForAsync(timeout: slow);

    // Off the page: the pointer is where the customer's card was, and whatever is drawn there
    // next would be drawn as hovered over.
    await page.Mouse.MoveAsync(0, 0);
    return page;
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Setup/PortalBrowserTests.cs#L36-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePortalBrowserPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->
