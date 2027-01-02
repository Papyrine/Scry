# Security

Scry's governing assumption is that the client is hostile: the generated code, the LINQ and the request on the wire are all the attacker's to write. Brindle is built on the same assumption. Nothing the staff app does decides what a caller may read. The app could be replaced by a script, and the script would be shown the same rows.

This page says who a caller is, what each caller may read and where that is decided, what a hostile client is refused, and [what is not in place yet](#not-in-place-yet).


## Signing in

Signing in is a choice of who to be: eight seeded people and no passwords. **It is a demonstration.** The point of the app is what each caller is then shown, not how they proved who they are.

Everything after the sign-in is as a real application has it:

- A cookie, `brindle-session`: `HttpOnly`, `SameSite=Strict`, eight hours, sliding. Each person signed in to the browser has [one of their own](#several-people-in-one-browser) beside it.
- An authenticated principal on every request, carrying claims: whether the caller is staff, a repair firm or a customer, the key of their row, and for staff their role, region and authority limit.
- `CurrentCaller`, which reads those claims once per request. Every policy asks it, and deciding what a caller may read costs no query.
- The query endpoint requires authorization. A caller who has not signed in is answered 401, and an API caller is never redirected to a page.

`SameSite=Strict` is the defence against a request forged from another site: the browser does not send the cookie with one. It works because the app and its API are one origin, which is the gateway's doing.

### Several people in one browser

The same page as two people, side by side, is most of what there is to see here, and a browser keeps one set of cookies for all its tabs. So every sign-in leaves a cookie of its own, `brindle-session-priya`, and a tab says whose it is. The address carries the name, `?as=priya`, and every request the tab makes repeats it in a header, `Brindle-As`. A web socket's opening request can carry no header from a browser, so there the name is in the address.

<!-- snippet: brindleTabSignIn -->
<a id='snippet-brindleTabSignIn'></a>
```cs
public static class TabSignIn
{
    /// <summary>The header a tab names its person in.</summary>
    public const string Header = "Brindle-As";

    /// <summary>
    /// The same in an address, for what a browser gives no headers to: a web socket's opening
    /// request, and a page followed from a link.
    /// </summary>
    public const string Parameter = "as";

    internal const string SchemeName = "Tab";

    internal static string? Named(HttpRequest request)
    {
        // Escaped by the tab, since a header holds little more than ASCII.
        if (request.Headers[Header].ToString() is {Length: > 0} header)
        {
            return Uri.UnescapeDataString(header);
        }

        if (request.Query[Parameter].ToString() is {Length: > 0} asked)
        {
            return asked;
        }

        return null;
    }

    /// <summary>Signs someone in to this browser.</summary>
    /// <param name="tab">
    /// For one tab alone, as a link that names someone does. Otherwise they are also who the browser
    /// is from here on, wherever a request names nobody.
    /// </param>
    internal static async Task SignIn(HttpContext http, Caller caller, bool tab)
    {
        var principal = CallerClaims.Write(caller);
        http.Items[typeof(TabCookies)] = caller.Login;
        await http.SignInAsync(SchemeName, principal);
        if (!tab)
        {
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        }
    }

    /// <summary>
    /// For a tab that named nobody and is being told who it is. It names them from here on, so they
    /// are given the cookie they are then found by: theirs may have run out before the browser's did,
    /// or never have been written.
    /// </summary>
    internal static async Task Answered(HttpContext http, Caller caller)
    {
        if (Named(http.Request) is null &&
            !AgentKeys.Carried(http.Request))
        {
            await SignIn(http, caller, tab: true);
        }
    }

    /// <summary>
    /// Signs the caller out of this browser. Anyone else signed in to it stays so in their own tabs,
    /// and an address that names nobody then offers the choice of who to be.
    /// </summary>
    internal static async Task SignOut(HttpContext http, Caller caller)
    {
        http.Items[typeof(TabCookies)] = caller.Login;
        await http.SignOutAsync(SchemeName);
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}

/// <summary>The cookie of whoever a request names, in place of the one cookie every tab shares.</summary>
sealed class TabCookies :
    ICookieManager
{
    readonly ChunkingCookieManager cookies = new();

    public string? GetRequestCookie(HttpContext context, string key) =>
        cookies.GetRequestCookie(context, Name(context, key));

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options) =>
        cookies.AppendResponseCookie(context, Name(context, key), value, options);

    public void DeleteCookie(HttpContext context, string key, CookieOptions options) =>
        cookies.DeleteCookie(context, Name(context, key), options);

    // Whoever is signing in or out, where someone is, and otherwise whoever the request names.
    static string Name(HttpContext context, string key)
    {
        var login = context.Items[typeof(TabCookies)] as string ?? TabSignIn.Named(context.Request) ?? "";
        return $"{key}-{Uri.EscapeDataString(login)}";
    }
}
```
<sup><a href='/showcase/Brindle.Server/Callers/TabSignIn.cs#L13-L107' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTabSignIn' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**The name chooses a sign-in and is not one.** A request that names somebody who has not signed in to that browser is answered 401, and never as whoever else has. What signs somebody in is still `POST /api/session`, and the cookie it answers with.

<!-- snippet: brindleTabsTest -->
<a id='snippet-brindleTabsTest'></a>
```cs
[Test]
public async Task TwoTabsOfOneBrowserAreTwoPeople()
{
    var app = await SharedApp.Instance;
    var browser = new CookieJar(app.Handler());
    await new SessionClient(Tab(browser)).SignIn("priya");
    await new SessionClient(Tab(browser)).SignIn("marcus");

    // Every cookie goes with every request. Which of them it is made with is what the tab says.
    var adjuster = await Claims(Tab(browser, "priya"));
    var supervisor = await Claims(Tab(browser, "marcus"));

    await Assert.That(adjuster).IsEqualTo(await Claims((await app.As("priya")).Http));
    await Assert.That(supervisor).IsEqualTo(await Claims((await app.As("marcus")).Http));
    await Assert.That(adjuster).IsLessThan(supervisor);
}

[Test]
public async Task NamingSomeoneWhoHasNotSignedInIsRefused()
{
    var app = await SharedApp.Instance;
    var browser = new CookieJar(app.Handler());
    await new SessionClient(Tab(browser)).SignIn("marcus");

    // The name chooses a sign-in and is not one. Nor is it answered as whoever else is here.
    var tab = Tab(browser, "olive");
    await Assert.That(await new SessionClient(tab).Current()).IsNull();
    var refused = await Assert.ThrowsAsync<ScryRequestException>(() => Claims(tab));
    await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/TabTests.cs#L9-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTabsTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The name decides which of the browser's sign-ins checks the request, beside the key an agent holds:

<!-- snippet: brindleSignInSchemes -->
<a id='snippet-brindleSignInSchemes'></a>
```cs
// A person holds a cookie and an agent holds a key. A browser several people are signed in
// to holds a cookie for each, and its tabs say whose they are. What a request carries says
// which of the three checks it, and everything after that reads one principal.
schemes.AddPolicyScheme(SignIn, null, _ => _.ForwardDefaultSelector = Scheme);
schemes.AddScheme<AuthenticationSchemeOptions, AgentKeys>(AgentKeys.SchemeName, null);
schemes.AddCookie(Cookie);
schemes.AddCookie(
    TabSignIn.SchemeName,
    _ =>
    {
        Cookie(_);
        _.CookieManager = new TabCookies();
    });
```
<sup><a href='/showcase/Brindle.Server/BrindleServer.cs#L90-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSignInSchemes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`brindle-session` is whoever last chose who to be, on the sign-in page or from the menu. It answers for a request that names nobody: the operations tool's, and an address with no name in it. The staff app then puts the name in the address, so that a reload, a bookmark or a copied address is the same person whatever other tabs do.

<!-- snippet: brindleTabLoads -->
<a id='snippet-brindleTabLoads'></a>
```cs
async Task<Session?> Open()
{
    // Whoever the address names, and where it names nobody, whoever last signed in here.
    tab.Login = Named(navigation.Uri);
    var current = await client.Current();
    if (current is null &&
        tab.Login is { } named)
    {
        // A link that names somebody signs them in, to this tab and no other.
        current = await client.SignInToTab(named);
    }

    // From here on the tab is theirs, whoever signs in to another.
    tab.Login = current?.Login;
    return current;
}
```
<sup><a href='/showcase/Brindle.Web/Shared/SessionState.cs#L74-L91' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTabLoads' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| Address | Signed in | Not signed in |
| --- | --- | --- |
| `/claims/12` | Opens as whoever last chose, and becomes `/claims/12?as=priya` | The choice of who to be, then the claim |
| `/claims/12?as=marcus` | Opens as Marcus | Signs in as Marcus, in that tab alone, then opens |

- **A link that names somebody signs them in.** That is right for a demonstration with no passwords, where it saves the person following it a step. An application with real sign-ins sends them to its provider instead.
- **A copied address opens as the person it was copied from.** The part after the `?` can be left off to have it open as whoever follows it.
- **Signing out is one person's.** Other tabs stay signed in as the people they were. The browser is then nobody's, so an address that names nobody offers the choice.

Scry's explorers are pages at the same origin that know nothing of tabs. What they ask names nobody, and is answered as whoever the browser is. A link to one that names a person makes the browser theirs on the way, which is what The record in the privacy officer's rail does:

<!-- snippet: brindleHandOver -->
<a id='snippet-brindleHandOver'></a>
```cs
public static void UseHandOver(this WebApplication app, string page) =>
    app.Use(
        async (http, next) =>
        {
            var request = http.Request;
            if (HttpMethods.IsGet(request.Method) &&
                request.Path.StartsWithSegments(page) &&
                request.Query[TabSignIn.Parameter].ToString() is {Length: > 0} login)
            {
                // The same address without the name, which by then has done its work.
                var rest = QueryString.Create(request.Query.Where(_ => _.Key != TabSignIn.Parameter));
                var address = $"{request.PathBase}{request.Path}{rest}";

                // A path that starts with two slashes is under a page at the root, and a browser
                // would take it for another site's address. It signs nobody in and sends them nowhere.
                var data = http.RequestServices.GetRequiredService<ClaimsContext>();
                if (RedirectHttpResult.IsLocalUrl(address) &&
                    await SessionEndpoints.Find(data, login, http.RequestAborted) is { } caller)
                {
                    await TabSignIn.SignIn(http, caller, tab: false);
                    http.Response.Redirect(address);
                    return;
                }
            }

            await next(http);
        });
```
<sup><a href='/showcase/Brindle.Server/Callers/TabSignIn.cs#L116-L144' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleHandOver' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

If somebody else is then chosen in another tab, an explorer left open is answered as them.


### Replacing it

Moving to an identity provider replaces `SessionEndpoints` and nothing that reads `CurrentCaller`. Add the provider's handler beside the cookie's (OpenID Connect, for most), make it the challenge scheme, and in its token-validated event look the provider's subject up in the staff, supplier and policyholder tables and write the same claims `CallerClaims.Write` writes. The cookie stays as the session. The persona endpoints go.

The claims are a copy of the row as it was at sign-in. A member of staff whose region changes keeps the old one until their session ends, eight hours at most. An application that cannot wait that long re-reads the row on a schedule in the cookie's validation event.


## Signing keys

A sign-in cookie is encrypted with a key from ASP.NET Core Data Protection, and a node can only read a cookie written with a key it has. The default keeps keys on each node's own disk, which leaves a caller who signed in on one node a stranger to the next.

Brindle keeps them in the claims database, under one application name:

<!-- snippet: brindleDatabaseKeys -->
<a id='snippet-brindleDatabaseKeys'></a>
```cs
public static IServiceCollection AddDatabaseKeys(this IServiceCollection services)
{
    services
        .AddDataProtection()
        .SetApplicationName("Brindle");
    services
        .AddOptions<KeyManagementOptions>()
        .Configure<IServiceScopeFactory>((options, scopes) => options.XmlRepository = new DatabaseKeys(scopes));
    return services;
}
```
<sup><a href='/showcase/Brindle.Server/Callers/SigningKeys.cs#L11-L22' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDatabaseKeys' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That is not quite enough, and the integration tests found out how. A node with no key makes one. Two nodes asked for their first sign-in in the same moment each found none and each made one, and from then on each wrote cookies the other could not read. That is exactly what a first deployment behind a load balancer does.

So the first key is written by the migrator, before any node starts:

<!-- snippet: brindleFirstKey -->
<a id='snippet-brindleFirstKey'></a>
```cs
public static void EnsureFirst(string connectionString)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddDbContext<ClaimsContext>(_ => _.UseBrindle(connectionString));
    services.AddDatabaseKeys();
    using var provider = services.BuildServiceProvider();

    // Protecting anything makes Data Protection settle on a key to use, which is where it makes
    // one if there is none.
    provider
        .GetRequiredService<IDataProtectionProvider>()
        .CreateProtector("Brindle.FirstKey")
        .Protect([0]);
}
```
<sup><a href='/showcase/Brindle.Server/Callers/SigningKeys.cs#L35-L51' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFirstKey' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Later keys are no such race: Data Protection writes a new key days before it is used. `FirstSignInTests` asks for the failure directly, and `MigratorTests` checks that two runs of the migrator leave one key.

**The keys are stored unencrypted.** Anyone who can read the `SigningKeys` table can forge a sign-in as anyone. Production adds a key that wraps them and is held outside the database, with `ProtectKeysWithAzureKeyVault` or `ProtectKeysWithCertificate` on the same builder. Until then the table is as sensitive as a password file, and every API node's login can read it, as it must.


## Who reads what

Every source that holds anything about a person or a claim has a row policy. A policy narrows a query to the rows its caller may read **before** any operator the client sent, so a client's filter can only narrow further.

All of them derive from one base, whose default for every audience is no rows. A source is closed to an audience until its policy says what that audience may read:

<!-- snippet: brindleCallerPolicy -->
<a id='snippet-brindleCallerPolicy'></a>
```cs
abstract class CallerPolicy<T> :
    IReturnablePolicy<T>
{
    public IQueryable<T> Filter(IQueryable<T> source, ScryPolicyContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        return caller.Kind switch
        {
            CallerKind.Staff => ForStaff(source, caller, context),
            CallerKind.Supplier => ForSupplier(source, caller.Id, context),
            CallerKind.Policyholder => ForPolicyholder(source, caller.Id, context),
            _ => source.Where(_ => false)
        };
    }

    protected virtual IQueryable<T> ForStaff(IQueryable<T> source, Caller caller, ScryPolicyContext context) =>
        source.Where(_ => false);

    protected virtual IQueryable<T> ForSupplier(IQueryable<T> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => false);

    protected virtual IQueryable<T> ForPolicyholder(IQueryable<T> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => false);
}
```
<sup><a href='/showcase/Brindle.Server/Policies/CallerPolicy.cs#L11-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCallerPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The claim policy is then only the three rules:

<!-- snippet: brindleClaimPolicy -->
<a id='snippet-brindleClaimPolicy'></a>
```cs
sealed class ClaimPolicy :
    CallerPolicy<Claim>
{
    protected override IQueryable<Claim> ForStaff(IQueryable<Claim> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.RegionId == region);
    }

    protected override IQueryable<Claim> ForSupplier(IQueryable<Claim> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.Jobs.Any(job => job.SupplierId == supplier));

    protected override IQueryable<Claim> ForPolicyholder(IQueryable<Claim> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Policy!.PolicyholderId == holder);
}
```
<sup><a href='/showcase/Brindle.Server/Policies/ClaimPolicies.cs#L5-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each rule is an expression over the row. The server composes it into the query, so it runs in the database and a row the caller may not read is never loaded.

They are registered in one place, `BrindleScry.Configure` in `Brindle.Server`, which every host calls.

| Source | An adjuster | The rest of the staff | A repair firm | A customer |
| --- | --- | --- | --- | --- |
| `Claim` | Their region's | All | Those it was sent work on | Their own |
| `ClaimNote` | Their region's, short of legal advice | All. Legal advice for a supervisor and the fraud team only | None | None |
| `ClaimDocument` | Their region's | All | Photos and quotes on the claims it is working | Their own claims', short of the assessor's report |
| `Payment` | Their region's | All | None | Their own claims' |
| `RepairJob` | Their region's | All | Its own | Those on their own claims |
| `Party`, `Claimant`, `ThirdParty`, `Witness` | Their region's | All | None | None |
| `Policyholder` | Those with a claim in their region | All | Those whose claims it is working | Themselves |
| `Policy` | Those with a claim in their region | All | Those of the claims it is working, short of their sums. See [Which values](#which-values) | Their own |
| `StaffMember` | All | All | The adjuster on the claims it is working | The adjuster on their claims |
| `Supplier` | All | All | Itself | The firms working on their claims |
| `Delegation` | Their own | All for a supervisor and operations, their own for the rest | None | None |
| `RegionWorkload` | Their region's line | Every line | None | None |

`Region`, `CoverType` and `CatastropheEvent` have no policy. They are reference data, the same for everyone who has signed in.

Three things follow from how Scry applies a policy, and each has a test in `HostileClientTests`:

- **A policy is inherited.** The policy on `Party` closes `Claimant`, `ThirdParty` and `Witness` too, so asking for the subclass by name is no way round it.
- **A collection is read through its own source's policy.** A repair firm may read a claim it is working. That claim's notes are a collection of another source, and the firm reads none of them.
- **A path is as readable as its least readable step.** A customer may read the payments on their own claims. Who approved one is a member of staff, and the only member of staff a customer reads is the adjuster on their claim. So the approver's name, asked for through the payment, is null for the customer and a name for finance:

<!-- snippet: brindleLeastReadableStep -->
<a id='snippet-brindleLeastReadableStep'></a>
```cs
[Test]
public async Task ACustomerReachesNoApproverThroughAPaymentTheyMayRead()
{
    // Harriet may read the payments on her claims. Who approved one is a member of staff, and a
    // customer reads the adjuster on their claim and nobody else. A path is as readable as its
    // least readable step, so the name at the end of it is null for her and there for finance.
    var app = await SharedApp.Instance;
    var customer = await app.As("harriet");
    var finance = await app.As("felix");

    var hers = await customer.Query
        .Payment
        .OrderBy(_ => _.Id)
        .Select(_ => new Approval(_.Id, _.ApprovedBy!.Name))
        .Take(200)
        .ToListAsync();
    var ids = hers.Select(_ => _.Id).ToList();
    var same = await finance.Query
        .Payment
        .Where(_ => ids.Contains(_.Id))
        .OrderBy(_ => _.Id)
        .Select(_ => new Approval(_.Id, _.ApprovedBy!.Name))
        .Take(200)
        .ToListAsync();

    await Assert.That(hers).IsNotEmpty();
    await Assert.That(hers.All(_ => _.Approver is null)).IsTrue();
    await Assert.That(same.Count).IsEqualTo(hers.Count);
    await Assert.That(same.Any(_ => _.Approver is not null)).IsTrue();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/HostileClientTests.cs#L63-L94' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLeastReadableStep' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The claim page asks for that name whoever opens it, and shows the column to staff alone. What a page leaves out is a matter of layout. What the caller is sent was decided on the server.


## Which values

A row policy decides the rows. A mask decides, on a row the caller may read, whether they read one member of it. Where they may not, the member reads as null, wherever the query reads it: returned, filtered on, ordered by or added up.

The model marks the member. That is the model's to say, since a client is generated with room for the null: a masked `decimal` is a `decimal?` in every client.

<!-- snippet: brindleMaskedMembers -->
<a id='snippet-brindleMaskedMembers'></a>
```cs
/// <summary>
/// What Brindle has set aside to pay it. The desk's own figure: a customer who could read it would
/// know what Brindle expects to settle for.
/// </summary>
[Masked]
public decimal Reserve { get; set; }

/// <summary>
/// 0 to 100, from the screening run. High is suspicious. Read by the people who investigate, and
/// kept from the adjuster as well as the customer: a score that is known changes how a claim is handled.
/// </summary>
[Masked]
public int FraudScore { get; set; }
```
<sup><a href='/showcase/Brindle.Model/Entities/Claim.cs#L79-L93' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMaskedMembers' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The host says who reads it. Every mask derives from one base, which hands it the caller as the row policies' base does:

<!-- snippet: brindleCallerMask -->
<a id='snippet-brindleCallerMask'></a>
```cs
abstract class CallerMask<T> :
    IMaskPolicy<T>
{
    public Expression<Func<T, bool>> Visible(ScryPolicyContext context) =>
        Visible(context.Services.GetRequiredService<CurrentCaller>().Value);

    /// <summary>The rows the member is shown on, for that caller. An expression, so it runs in the database.</summary>
    protected abstract Expression<Func<T, bool>> Visible(Caller caller);

    protected static Expression<Func<T, bool>> Everywhere { get; } = _ => true;

    protected static Expression<Func<T, bool>> Nowhere { get; } = _ => false;
}
```
<sup><a href='/showcase/Brindle.Server/Masks/CallerMask.cs#L11-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCallerMask' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A mask is an expression over the row, as a row policy is, so it can show a member on some rows and not on others. A customer's own details are shown to the customer on their own row, and to the part of the staff whose work needs them:

<!-- snippet: brindlePolicyholderMask -->
<a id='snippet-brindlePolicyholderMask'></a>
```cs
abstract class PolicyholderMask :
    CallerMask<Policyholder>
{
    protected sealed override Expression<Func<Policyholder, bool>> Visible(Caller caller)
    {
        if (caller.Kind == CallerKind.Policyholder)
        {
            // Their own row and no other. The row policy already keeps a customer to that row; saying
            // it again here means the value does not depend on the policy staying as it is.
            var holder = caller.Id;
            return _ => _.Id == holder;
        }

        return caller.IsStaff && ToStaff(caller) ? Everywhere : Nowhere;
    }

    /// <summary>Whether that member of staff reads it.</summary>
    protected abstract bool ToStaff(Caller caller);
}

/// <summary>Where settlements are paid: finance, who pay into it.</summary>
sealed class BankDetailsMask :
    PolicyholderMask
{
    protected override bool ToStaff(Caller caller) =>
        caller.Is(StaffRole.Finance);
}
```
<sup><a href='/showcase/Brindle.Server/Masks/PeopleMasks.cs#L6-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePolicyholderMask' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| Member | Read by |
| --- | --- |
| `Claim.ClaimedAmount` | Staff, and the customer on their own claim. Not a repair firm, which is sent the claim to quote for the work |
| `Claim.Reserve` | Staff |
| `Claim.FraudScore` | A supervisor and the fraud team. Not the adjuster working the claim |
| `Policy.SumInsured`, `Policy.Excess` | Staff, and the customer on their own policy. Not a repair firm |
| `Policyholder.DateOfBirth` | Staff, and the customer on their own row |
| `Policyholder.BankAccount` | Finance, and the customer on their own row |
| `Policyholder.NationalId` | The fraud team and the privacy officer, and the customer on their own row |
| `StaffMember.Login`, `StaffMember.AuthorityLimit` | Staff |

A marked member with no policy is refused at startup, so none is shown or hidden by default. `MaskTests.WhatEachPersonaIsShown` asks as each of the eight people and records how many of the rows they read show each member, so a change to who reads what is a reviewed change to that file.

`Policyholder.Login` and `Supplier.Login` are not masked. No query has a use for them, so the model hides them from every caller, with `[QueryIgnore]`.

`Policyholder.NationalId` is also marked `[Sensitive]`, which is about where a value may be left and not about who reads it. It is never written in an address, and an answer holding it is one no cache may keep, the browser's included. A claim's page asks for it [apart from the rest](queries.md#one-value-asked-for-apart), so that the rest can be kept.

Hiding a value in the answer alone would leave it readable one question at a time, which is why the null is read everywhere:

<!-- snippet: brindleMaskedFilter -->
<a id='snippet-brindleMaskedFilter'></a>
```cs
[Test]
public async Task AHiddenValueCannotBeFoundByFilteringOnIt()
{
    // A repair firm may read the customer whose job it has, and not their bank account. Hiding
    // only the value it is sent would leave the account readable a character at a time: a filter
    // on it, asked once per guess. The filter reads the null too.
    var app = await SharedApp.Instance;
    var firm = await app.As("tomas");
    var finance = await app.As("felix");

    var guessed = await firm.Query.Policyholder.CountAsync(_ => _.BankAccount!.StartsWith("GB"));
    var read = await finance.Query.Policyholder.CountAsync(_ => _.BankAccount!.StartsWith("GB"));

    await Assert.That(await firm.Query.Policyholder.CountAsync()).IsEqualTo(1);
    await Assert.That(guessed).IsEqualTo(0);
    await Assert.That(read).IsGreaterThan(0);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/MaskTests.cs#L58-L76' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMaskedFilter' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The same holds for an ordering and for a sum, and `MaskTests` asks for each. The sum found a fault in Scry itself: a `Sum` over a member hidden from the caller on every row was answered 500 by SQL Server, which will not add up a `NULL` that has no type. It is fixed in the library, with tests there for every aggregate and every function over a hidden value.


## What a hostile client is refused

`HostileClientTests` is a hostile client. Each test asks for something its caller must not have, by the most direct route, and passes only when the server says no. `SessionTests` does the same for a caller who has not signed in.

| Asked | Answered |
| --- | --- |
| A member the model hides, `Claim.Version`, written into the request by hand | 400, "not allow-listed" |
| More rows than `MaxPageSize`, 200 | 400, naming the limit |
| Any query, with no sign-in | 401 |
| Another region's claims, by filtering on the region's name | No rows. The policy had already narrowed the query |
| The desk's notes, as a repair firm, directly and through a claim | No rows |
| Notes carrying legal advice, as an adjuster | No rows |
| Who approved a payment, as the customer it is to be paid to | Null |
| What was claimed and what the policy insures, as the firm doing the repair | Null, on a policy and a claim it may otherwise read |
| Archived claims, by a query that asks to read past the filter hiding them, as an adjuster, a firm or a customer | 403. See [the archive](queries.md#the-archive) |
| An archived claim, by its id or through its notes or its policy, without asking past the filter | No rows, for a caller who may read the archive as for one who may not |
| A page's cursor with one character changed | 400. A cursor is sealed, and one that was altered is no cursor |
| The rest of a list, with a cursor issued to somebody who reads more of it | The asker's own rows from that place on. A cursor says where a page ended and carries no permission |
| A member masked from the caller, by filtering, ordering or adding it up | The null it reads as. See [Which values](#which-values) |
| The whole dashboard, as a repair firm or a customer | Their own few rows counted, no line of the workload view, and nought for the sum of a reserve they are not shown. See [who it is for](queries.md#who-it-is-for) |
| A document's file, by a key the caller guessed or was never shown | 404, the same as for a key nobody holds. See [who is handed one](queries.md#who-is-handed-one) |
| The photos of a job, as the firm that has finished it | 404, though the firm still lists them |
| A query that is allowed and fails in the database | 500, with nothing of the database in it |

Each of these is a query the server was willing to read. A server can also refuse every query its own clients do not ask, which Brindle's browser tests hold it to and no deployment of it does: see [a server that answers nothing else](contracts.md#a-server-that-answers-nothing-else).

Cached answers are scoped to the caller, `CacheScope`, so an answer for one person is never handed to the next to sign in. The tag on an answer is made from who asked, so the next person to sign in on the same browser is confirmed nothing either: see [whose answer it is](queries.md#whose-answer-it-is).

### A failure

A client can make a query fail whenever it likes: every part of a division by zero is allowed. So what a failure says matters. The message is SQL Server's and may name a table or a column, and the client is told none of it.

Scry keeps no log of its own. It hands the real message to the host's auditors, and with none registered a failure is a 500 nobody can explain. Every Brindle host registers this one:

<!-- snippet: brindleFailureLog -->
<a id='snippet-brindleFailureLog'></a>
```cs
sealed partial class FailureLog(ILogger<FailureLog> log) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (entry.Outcome != ScryQueryOutcome.Failed)
        {
            return;
        }

        var asked = entry switch
        {
            {Command: { } command} => $"command {command.Command}",
            {Attachment: { } attachment} => $"attachment {attachment.Root}.{attachment.Member}",
            {Request: { } request} => $"query on {request.Root}",
            _ => "batch"
        };
        Failed(log, asked, entry.Duration.TotalMilliseconds, entry.Error);
    }

    [LoggerMessage(LogLevel.Error, "Scry {Asked} failed after {Milliseconds:0} ms: {Error}")]
    static partial void Failed(ILogger log, string asked, double milliseconds, string? error);
}
```
<sup><a href='/showcase/Brindle.Server/FailureLog.cs#L10-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFailureLog' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`FailureTests` asks for a division by zero, and reads both what the client was told and what the host logged:

<!-- snippet: brindleFailureTest -->
<a id='snippet-brindleFailureTest'></a>
```cs
[Test]
public async Task AFailureTellsTheClientNothingAndTheLogWhatItWas()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");
    var zero = 0m;

    // Every part of this is allowed: the member, the operator and the constant. It fails where
    // SQL Server divides.
    var refused = await Assert.ThrowsAsync<ScryRequestException>(
        () => desk.Query
            .Claim
            .OrderBy(_ => _.Id)
            .Select(_ => new Ratio(_.ClaimedAmount / zero))
            .Take(1)
            .ToListAsync());

    await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
    await Assert.That(refused.Body).DoesNotContain("zero");

    var logged = app.Log.Lines.Where(_ => _.Text.Contains("query on Claim")).ToList();
    await Assert.That(logged).HasSingleItem();
    await Assert.That(logged[0].Level).IsEqualTo(LogLevel.Error);
    await Assert.That(logged[0].Text).Contains("Divide by zero");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/FailureTests.cs#L12-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFailureTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## What a browser is told

Every page and file the gateway serves carries a content security policy, the browser's instruction for what that page may load and run:

<!-- snippet: brindleContentPolicy -->
<a id='snippet-brindleContentPolicy'></a>
```cs
public static string Value { get; } = string.Join(
    "; ",
    // Anything not named below comes from this origin or not at all.
    "default-src 'self'",
    // The app's own files, and the WebAssembly they compile. No inline script, and no eval.
    "script-src 'self' 'wasm-unsafe-eval'",
    // One stylesheet. A style attribute or a style element is refused, so the app has neither.
    "style-src 'self'",
    // A picture the app was sent as bytes is drawn from a data address. An image runs nothing.
    "img-src 'self' data:",
    // The API is this origin, and the app talks to nothing else.
    "connect-src 'self'",
    "object-src 'none'",
    "base-uri 'self'",
    "form-action 'self'",
    // Not to be shown inside anybody else's page.
    "frame-ancestors 'none'");
```
<sup><a href='/showcase/Brindle.Gateway/ContentPolicy.cs#L9-L27' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleContentPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It names no other origin and allows nothing inline. The staff app is written to fit: one stylesheet, no `style` attribute anywhere, and no script in the page that is not a file. `'wasm-unsafe-eval'` is what lets the browser compile the .NET runtime, and is the only allowance in it.

Blazor encodes everything it renders, so a note that reads `<script>` is shown as those eight characters. The policy is for the day something gets past that. It is tested from both sides. Every browser test fails if its page logged a refusal, which holds the app to its own policy. And one test does what an injected note would:

<!-- snippet: brindlePolicyBites -->
<a id='snippet-brindlePolicyBites'></a>
```cs
[Test]
public async Task AStyleOrAScriptWrittenIntoThePageIsRefused()
{
    var page = await SignedIn("priya");
    var refusals = Refusals();

    // What text that got past the encoder would try: a style element and a style attribute to
    // hide the page, and a script of its own.
    var outcome = await page.EvaluateAsync<string[]>(
        """
        () => {
            const shell = document.querySelector('.shell');

            const style = document.createElement('style');
            style.textContent = '.shell { display: none }';
            document.head.append(style);

            shell.setAttribute('style', 'display: none');

            const script = document.createElement('script');
            script.textContent = 'window.planted = true';
            document.head.append(script);

            return [getComputedStyle(shell).display, String(window.planted === true)];
        }
        """);

    // The page is still there, the script did not run, and the browser said so three times.
    await Assert.That(outcome[0]).IsNotEqualTo("none");
    await Assert.That(outcome[1]).IsEqualTo("false");
    await Assertions.Expect(page.Locator(".shell")).ToBeVisibleAsync();

    var patience = Stopwatch.StartNew();
    while (refusals.Count < 3 &&
           patience.Elapsed < TimeSpan.FromSeconds(10))
    {
        await Task.Delay(50);
    }

    await Assert.That(refusals.Count(_ => _.Contains("style-src", StringComparison.Ordinal))).IsEqualTo(2);
    await Assert.That(refusals.Count(_ => _.Contains("script-src", StringComparison.Ordinal))).IsEqualTo(1);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/ContentPolicyTests.cs#L11-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePolicyBites' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The gateway adds the policy to what it answers itself. An answer from the API is JSON, is a node's own, and is passed on as it came. `GatewayTests` holds both:

<!-- snippet: brindlePolicySent -->
<a id='snippet-brindlePolicySent'></a>
```cs
[Test]
[Arguments("")]
[Arguments("claims/41")]
[Arguments("css/app.css")]
public async Task EverythingTheGatewayServesCarriesThePolicy(string path)
{
    // The app's first page, a deep link answered with that page, and a file.
    using var client = Topology.Client(Topology.Url, new());

    using var response = await client.GetAsync(path);

    var policy = response.Headers.GetValues("Content-Security-Policy").Single();
    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
    await Assert.That(policy).Contains("default-src 'self'");
    await Assert.That(policy).Contains("script-src 'self' 'wasm-unsafe-eval'");
    await Assert.That(policy).Contains("style-src 'self'");
    await Assert.That(policy).Contains("frame-ancestors 'none'");

    // The two words that would undo it.
    await Assert.That(policy).DoesNotContain("unsafe-inline");
    await Assert.That(policy).DoesNotContain("'unsafe-eval'");
    await Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/GatewayTests.cs#L10-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePolicySent' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## An endpoint that says what was run

The Lens can show the SQL a query became, and asks the API for it at `/api/lens/explain`. The endpoint validates the query and applies the caller's row policies and masks as for an answer, so it shows nobody a row or a value, and a query refused as a query is refused there too. What it does show is the schema: table and column names, and the shape of each policy. That is for a demonstration and not for production, so it is mapped in Development and otherwise only where `Brindle:Lens:Explain` is `true`. It requires a signed-in caller, and off it is a 404. [The Lens](lens.md#what-the-server-ran) has the code and its tests.


## Who may change what

Reading is half of it. Everything that changes a claim is a command, and a command is checked in the same place as a query's rows, by classes written the same way: the server asks who is sending it before it reads what was sent, finds the row through the row policies above, and only then asks the command's own rule. A row its caller cannot read is, to a command as to a query, not there.

[Commands](commands.md) has the order of those checks, the table of who may send which, and `CommandTests.WhoMaySendWhat`, the reviewed record of it. Three things about them belong on this page:

- **What a page offers is what the server would take.** A button's state is the server's answer for that caller and that row, read with the row. Sending the command anyway meets the same rule again.
- **A refusal tells a caller nothing they could not read.** The policies run before the validators, so somebody who may not lodge a claim is not told which policy numbers exist, and a customer who tries another customer's policy number is answered as for a number that is not there.
- **A query held open is checked every time it runs.** A live query is the caller's query run again by the server, through the same row policies and masks, as that caller. Somebody who may not read a note is not sent it when it is written, and is not sent that anything was. The hub that carries held queries over a web socket is held to the same sign-in as the HTTP endpoint, and the cookie is `SameSite=Strict`, so a page on another site cannot open a socket in a visitor's name. [Live queries](live.md) has both.
- **The worker trusts the API.** It has no sign-in, and does what is on its queue. What reaches the queue was checked by the node that put it there, and the queue is a table only the hosts can write to.


## What was sent, afterwards

Everything above decides what a caller is sent. [The record](audit.md) proves it afterwards: every answer is written, with its caller, its rows and its bytes, before it leaves, and a node outside Development will not start with nowhere to write it. Reading the record is the privacy officer's alone, through a host of its own, and each reading is recorded too.

An agent is a caller: a program that signs in with a key and asks as one member of staff. It is shown what that person is shown, may change nothing, and is named beside them in the record. The query explorer is the same endpoint with an editor in front of it, served to staff. [Agents and the explorer](agents-and-explorer.md) has both.

The gateway sets the staff app's content policy on what it serves itself. What it forwards, from the API and from the audit host, carries that host's own policy and no second one.


## Not in place yet

Brindle is part-built, and these are the gaps that matter to this page. Each is planned, and none is hidden by the app.

- **The signing keys are unencrypted at rest**, as [above](#signing-keys).
- **No transport security is configured.** Every scenario runs on plain HTTP on one machine, and the cookie is marked secure only when the request was. Behind TLS the cookie's policy becomes `Always`, and a host behind a proxy needs forwarded headers.
- **Scry's other limits are at their defaults.** Only `MaxPageSize` has been set on purpose.
- **An agent's key is a setting.** As the persona picker stands in for an identity provider, a configured key stands in for a token one would issue. [Agents](agents-and-explorer.md) says what replaces it.
- **The record's key and the cursor key are settings too**, and a deployment keeps both as secrets.
