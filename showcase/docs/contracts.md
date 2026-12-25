# Contracts

The contract between Brindle's server and its clients is what a client may ask: which sources there are, which members each has, which values an enum takes, and the limits a request is held to. It is not an API written by hand. It is read off the model, `Brindle.Model`, by the annotations on it.

This page covers where the contract comes from and how a change to it is reviewed. How a released contract is then changed without breaking the clients already deployed is not written yet: those scenarios are a later stage of the build.


## Where it comes from

A type is in the contract when the model opts it in: `[Queryable]` on a class, `[QueryableView]` on a view's row, `[QueryablePoco]` on a type with no table. A scalar or a navigation of such a type is in unless `[QueryIgnore]` keeps it on the server, and a collection is in when `[QueryableCollection]` opts it in. Everything else about the model is invisible to a client: the `DbContext`, the migrations, a table with no annotation such as `SigningKeys`. [Annotations](../../docs/annotations.md) has the full rules.

Two readers take the contract from the same assembly:

- **The server**, at startup, by reflection. This is the allow-list every request is checked against, and the only one that counts.
- **The client's build**, from the built DLL on disk. Scry's source generator writes a query type for each source into `Brindle.Client`, which never references the model.

So the client is generated from the model and cannot see past the annotations, and the server does not trust that it was.

<!-- snippet: brindleModelPath -->
<a id='snippet-brindleModelPath'></a>
```csproj
<PropertyGroup>
  <ScryModelDll>$(MSBuildThisFileDirectory)..\Brindle.Model\bin\$(Configuration)\net11.0\Brindle.Model.dll</ScryModelDll>
</PropertyGroup>
```
<sup><a href='/showcase/Brindle.Client/Brindle.Client.csproj#L10-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleModelPath' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Brindle.Client` holds the one copy of the generated types, and every query the application makes is a named method there. [Architecture](architecture.md#the-projects-and-what-may-reference-what) shows one.


## The contract is approved

The server can describe its contract, and a test snapshots the description:

<!-- snippet: brindleContractTest -->
<a id='snippet-brindleContractTest'></a>
```cs
[Test]
public async Task TheSurfaceAClientCanAskOf()
{
    var app = await SharedApp.Instance;
    var processor = app.Services.GetRequiredService<ScryProcessor>();

    await Verify(ContractText.Render(processor.Describe()));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ContractTests.cs#L8-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleContractTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The snapshot is [`ContractTests.TheSurfaceAClientCanAskOf.verified.txt`](../Brindle.Tests/Api/ContractTests.TheSurfaceAClientCanAskOf.verified.txt): about 260 lines of text, written to be read in a diff. A few of them:

```
limits
  wire version: 2
  endpoint: /api/query
  largest page: 200

sources
  Claim: entity of ClaimQueryModel
  RegionWorkload: view of RegionWorkloadQueryModel

type PolicyholderQueryModel
  Name: string
  NationalId: string, sensitive
  Policies: list of <PolicyQueryModel>

enum ClaimStatus : int
  Lodged = 0
  Assessing = 1
```

Any change to what a client may ask moves that file, and the test fails until the change is accepted. That makes a contract change something a reviewer is shown, in the pull request that makes it, as the lines it adds and removes:

- A line added is a member, a source or an enum value a client may now ask for. Clients already deployed are unaffected.
- A line removed or changed is something a deployed client may still be asking for.

Accept an intended change by moving the received file over the verified one.

The schema stamp is left out of the snapshot. It is a hash of the same content, so it would change in every diff and say nothing the diff does not.


## What else moves with the contract

A change to the model is rarely the contract's alone. The same change usually needs:

| Also | Held by |
| --- | --- |
| A migration | `MigrationTests.EveryModelChangeHasAMigration`. See [Database](database.md#changing-the-schema) |
| A policy, where the new source is about a person or a claim | Nothing automatic: a source with no policy is open to everyone who has signed in. Add it to `RowPolicyTests`, whose snapshot counts each source as each persona |
| The named queries that read it | The compiler: `Brindle.Client` is generated again from the new model on the next build |
