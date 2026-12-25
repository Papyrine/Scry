# Security

Scry's governing assumption is that the client is hostile: the generated code, the LINQ and the request on the wire are all the attacker's to write. Brindle is built on the same assumption. Nothing the staff app does decides what a caller may read. The app could be replaced by a script, and the script would be shown the same rows.

This page says who a caller is, what each caller may read and where that is decided, what a hostile client is refused, and [what is not in place yet](#not-in-place-yet).


## Signing in

Signing in is a choice of who to be: eight seeded people and no passwords. **It is a demonstration.** The point of the app is what each caller is then shown, not how they proved who they are.

Everything after the sign-in is as a real application has it:

- A cookie, `brindle-session`: `HttpOnly`, `SameSite=Strict`, eight hours, sliding.
- An authenticated principal on every request, carrying claims: whether the caller is staff, a repair firm or a customer, the key of their row, and for staff their role, region and authority limit.
- `CurrentCaller`, which reads those claims once per request. Every policy asks it, and deciding what a caller may read costs no query.
- The query endpoint requires authorization. A caller who has not signed in is answered 401, and an API caller is never redirected to a page.

`SameSite=Strict` is the defence against a request forged from another site: the browser does not send the cookie with one. It works because the app and its API are one origin, which is the gateway's doing.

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
<sup><a href='/showcase/Brindle.Server/Callers/SigningKeys.cs#L15-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDatabaseKeys' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Server/Callers/SigningKeys.cs#L39-L55' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFirstKey' title='Start of snippet'>anchor</a></sup>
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
| `Policy` | Those with a claim in their region | All | None | Their own |
| `StaffMember` | All | All | The adjuster on the claims it is working | The adjuster on their claims |
| `Supplier` | All | All | Itself | The firms working on their claims |
| `Delegation` | Their own | All for a supervisor and operations, their own for the rest | None | None |
| `RegionWorkload` | Their region's line | Every line | None | None |

`Region`, `CoverType` and `CatastropheEvent` have no policy. They are reference data, the same for everyone who has signed in.

Three things follow from how Scry applies a policy, and each has a test in `HostileClientTests`:

- **A policy is inherited.** The policy on `Party` closes `Claimant`, `ThirdParty` and `Witness` too, so asking for the subclass by name is no way round it.
- **A collection is read through its own source's policy.** A repair firm may read a claim it is working. That claim's notes are a collection of another source, and the firm reads none of them.
- **A path is as readable as its least readable step.** A repair firm may read the customer whose job it has, and may not read their policy. The workboard names a customer by way of the policy, so for a firm that name is null, and the page says "Not shown".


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
| A customer's name through a policy the caller may not read | Null |

Cached answers are scoped to the caller, `CacheScope`, so an answer for one person is never handed to the next to sign in.


## Not in place yet

Brindle is part-built, and these are the gaps that matter to this page. Each is planned, and none is hidden by the app.

- **No member is masked.** A caller who may read a row may read every allow-listed member of it. A customer can read the fraud score and the reserve on their own claim, and a repair firm can read the bank account, date of birth and national identifier of a customer whose job it has. Scry's `[Masked]` is how those are hidden per caller and per row, and it is the next thing to be built.
- **The signing keys are unencrypted at rest**, as [above](#signing-keys).
- **No transport security is configured.** Every scenario runs on plain HTTP on one machine, and the cookie is marked secure only when the request was. Behind TLS the cookie's policy becomes `Always`, and a host behind a proxy needs forwarded headers.
- **No Content-Security-Policy** is sent with the staff app.
- **Scry's other limits are at their defaults.** Only `MaxPageSize` has been set on purpose.
- **Nothing is recorded.** Who was sent which customer's data is the disclosure audit's job, which is not on yet.
