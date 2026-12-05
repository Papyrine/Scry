# Capabilities

A [command](commands.md#what-a-caller-may-do) tells a screen whether its button can be pressed: `CanCreateEmployee` for the caller, and `CanDeleteEmployee` on every row. Some of what a screen enables is not a command. A caller may or may not open the archive, impersonate an access group, or pin a board to the front page. The server enforces each of these wherever it happens, and the client needs only to know whether to show it. A capability is that question without the command: declared on the model, decided by a policy on the server, and read by the client exactly as a command's capability is.


## Declaring a capability

`[Capability]` goes on a class in the model. The class names the capability, and nothing else of it is read. An untargeted capability is about the caller alone:

<!-- snippet: untargetedCapability -->
<a id='snippet-untargetedCapability'></a>
```cs
[Capability(Policy = typeof(ViewArchivePolicy))]
public class ViewArchive;

public sealed class ViewArchivePolicy :
    ICapabilityPolicy<ViewArchive>
{
    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<Archivist>()?.Allowed == true)
        {
            return null;
        }

        return "Only an archivist may view the archive.";
    }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L305-L322' title='Snippet source file'>snippet source</a> | <a href='#snippet-untargetedCapability' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A targeted capability names the queryable entity it is about, and is decided row by row:

<!-- snippet: targetedCapability -->
<a id='snippet-targetedCapability'></a>
```cs
[Capability(typeof(Board), Policy = typeof(PinPolicy))]
public class Pin;
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L324-L327' title='Snippet source file'>snippet source</a> | <a href='#snippet-targetedCapability' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- **`Name`** overrides the name a client reads it by, which is the class name by default.
- **`Policy`** names the policy that decides it. A host can attach one instead (see [Replacing the policy](#replacing-the-policy)). A capability with neither refuses to start, since nothing would decide it.
- **The target** must be an opted-in entity. A view or a POCO source has no row the database can decide for, so either refuses to start.

A capability and a command share one set of names. Two capabilities with one name, or a capability named as a command is, refuse to start. So do a capability that would add a member its target already has, and a class carrying both `[Command]` and `[Capability]`. The generator reports each of these at build time, and a target that is not an entity, so a model the server would refuse for any of them generates no client. A missing policy is the server's alone to find, since the generator never reads a policy.


## Writing the policy

<!-- snippet: capabilityPolicyInterface -->
<a id='snippet-capabilityPolicyInterface'></a>
```cs
public interface ICapabilityPolicy<TCapability>
{
    string? Refuse(ScryPolicyContext context);
}

/// <summary>
/// Decides, for a targeted capability, which rows of <typeparamref name="TEntity"/> the caller has it
/// for, and why not each of the others: an expression answering null for a row the caller has it for,
/// and the reason for one it does not. Run in the database, as the row's <c>Can{Capability}</c> and its
/// <c>WhyNot{Capability}</c>.
/// </summary>
/// <remarks>
/// <para>
/// Asked only where <see cref="ICapabilityPolicy{TCapability}.Refuse"/> answered null: a caller refused
/// outright is refused on every row, for that reason.
/// </para>
/// <para>
/// Every reason is a string literal — <c>_ => _.Inactive ? "It is deactivated" : null</c> — refused
/// otherwise, as a command's are. What chooses between them may read anything a row condition may; a
/// reason built from the row's values could read through no policy, and tell the caller about rows it
/// may not see.
/// </para>
/// </remarks>
public interface ICapabilityPolicy<TCapability, TEntity> :
    ICapabilityPolicy<TCapability>
{
    Expression<Func<TEntity, string?>> RefuseRow(ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/ICapabilityPolicy.cs#L15-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-capabilityPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Refuse` is the caller-wide rule. It answers null where the caller has the capability, and otherwise the reason the caller is shown. `RefuseRow`, for a targeted capability, is the per-row rule: an expression run in the database, answering null for a row the caller has it for and the reason for each row it does not.

<!-- snippet: targetedCapabilityPolicy -->
<a id='snippet-targetedCapabilityPolicy'></a>
```cs
public sealed class PinPolicy :
    ICapabilityPolicy<Pin, Board>
{
    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<Archivist>()?.Allowed == true)
        {
            return null;
        }

        return "Only an archivist may pin a board.";
    }

    public Expression<Func<Board, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Archived
            ? "An archived board cannot be pinned."
            : _.Private
                ? "A private board cannot be pinned."
                : null;
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L329-L350' title='Snippet source file'>snippet source</a> | <a href='#snippet-targetedCapabilityPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The policy is resolved from the request's services where it was registered, and constructed otherwise. It is asked once per call, however many rows read it. `RefuseRow` is asked only where `Refuse` answered null: a caller refused outright is refused on every row, for that reason.

Every reason in `RefuseRow` is a string literal, as a [command's](commands.md#saying-why) are. What chooses between them may read anything a row condition may, but a reason built from the row's values is refused whenever the policy is asked, and at startup where the server probes its policies (`ProbePoliciedNavigations`). Such a reason would read through no policy, and could tell the caller about a row it may not see.


## Reading it

An untargeted capability is read through the generated facade, beside the commands: `Query.Commands.CanViewArchive` and `Query.Commands.WhyNotViewArchive`, or `Client.Can("ViewArchive")` and `Client.WhyNot("ViewArchive")`. Both are read from the same capabilities response as the commands' are, so they behave the same way. Each is `false` (or `null`) until the server has answered, `Client.Ready` completes when it has, and `CapabilitiesChanged` is raised when either changes.

A targeted capability is read there too, as whether the caller has it at all, and its target's query model also gains `CanPin` and `WhyNotPin`, decided row by row:

<!-- snippet: targetedCapabilityUsage -->
<a id='snippet-targetedCapabilityUsage'></a>
```cs
var boards = await Boards(processor, context, Grant(true))
    .IgnoreQueryFilters()
    .OrderBy(_ => _.Name)
    .Select(_ => new {_.Name, _.CanPin, _.WhyNotPin})
    .ToListAsync();
```
<sup><a href='/src/Scry.Tests/CapabilityTests.cs#L80-L86' title='Snippet source file'>snippet source</a> | <a href='#snippet-targetedCapabilityUsage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each pair behaves as a command's does. `WhyNot*` is null exactly where `Can*` is true, and otherwise holds the reason the policy gave. A capability policy always gives one, since a null reason is what says the caller has it. The row members are ordinary members: the default projection includes them, a query can filter, order and group by them, and a [live query](live-queries.md) computes them again on every run.

In [TypeScript](typescript.md), `commands.can("viewArchive")` and `commands.whyNot("pin")` read a capability as they read a command. A capability has nothing to send, so `commands.send` has no function for it.


## Replacing the policy

`AddCapabilityPolicy` attaches a policy in the host, replacing the one the model names:

<!-- snippet: addCapabilityPolicy -->
<a id='snippet-addCapabilityPolicy'></a>
```cs
static ScryProcessor replaced = ScryProcessor.Create<TestContext>(
    options =>
    {
        options.AddPocoSource<Holiday>(_ => Holiday.Seed());
        options.AddCapabilityPolicy<Pin, NoPinning>();
    });
```
<sup><a href='/src/Scry.Tests/CapabilityTests.cs#L32-L39' title='Snippet source file'>snippet source</a> | <a href='#snippet-addCapabilityPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The policy has to implement `ICapabilityPolicy<TCapability>` for the capability it is registered for. A row policy for an untargeted capability, or for an entity other than the capability's target, refuses to start. So does a registration for a class that carries no `[Capability]`.


## Commands off

A capability sends nothing, so it needs no command machinery. A host that declares capabilities but leaves `MaxPendingCommands` at zero still maps `GET {pattern}/capabilities`, which answers with the capabilities alone, and leaves the command routes unmapped. Over [SignalR](live-queries.md#over-signalr-instead-of-http) the hub's capabilities method answers the same way. For the same reason a [read-only server](commands.md#a-server-that-takes-no-commands) leaves capabilities as they are: the switch stops commands, and a capability is decided by its policy alone. A capability whose action writes somewhere else asks the same switch in its own policy.


## What it changes

- **The schema stamp.** Adding, removing or renaming a capability, or changing its target, changes the [stamp](schema-versioning.md), since a targeted one adds two members to its target's query model.
- **Caching.** A targeted capability's rows depend on who asked, so its target is caller-dependent, and a host serving it with `QueryFreshness` must set `CacheScope`. See [Caching](caching.md).
- **Introspection.** The description lists each capability by name, with its target, so the [explorer](explorer.md) and the [TypeScript](typescript.md) generator see the same surface the C# generator does.


## Security

A capability is advisory. It says what a screen should offer, and enforces nothing: whatever it allows is checked where it happens, by the handler, endpoint or query that does it. A client that ignores it gains nothing, since the server decides again wherever the capability matters.

What it tells a caller is the policy's to decide. Each reason is host text, shown as written, so it says nothing the policy did not choose to say. A targeted capability's row members are computed after the target's [row policies](policies.md), so a row the caller may not see is never decided, and a reason is never built from a row's values. Lifting the model's [query filters](query-filters.md) lifts nothing of a capability's policy.
