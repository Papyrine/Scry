# Masked members

A [row policy](policies.md) decides which rows a caller sees. A mask policy decides, row by row, whether the caller may read the value of a masked member. Where it may not, the value reads as null, wherever the query reads it: returned, filtered, ordered, grouped, or folded into an aggregate. The caller cannot tell that null from one the column holds. It is the mechanism for pay that only payroll reads, a contact detail only its owner's team reads, or a field that only a row's author may see.


## Marking a member

`[Masked<TPolicy>]` goes on the model, naming the policy that decides where the member is shown:

<!-- snippet: maskedMembers -->
<a id='snippet-maskedMembers'></a>
```cs
[Masked<PayPolicy>]
public decimal Rate { get; set; }

[Masked<PayPolicy>]
public string? BankAccount { get; set; }
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L202-L208' title='Snippet source file'>snippet source</a> | <a href='#snippet-maskedMembers' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Any member a query reads can be masked: a value, a string or `byte[]`, a navigation, a collection of rows, or a collection of values. What each reads as where it is hidden:

| Member | Where it is hidden it reads as |
| --- | --- |
| A value type that is never null (`decimal`, `int`, `Guid`, an enum) | null, so it is generated as its nullable: `decimal?` |
| A string or a `byte[]` | null, so it is generated as nullable, `string?` or `byte[]?`, even where the model declares it non-nullable |
| A navigation | no row: every member read through it is null, and a nested object built from it has null members |
| A collection | no elements: a count of it is zero, `Any` is false, a sum is zero, and a projected list is empty |

The marking is on the model rather than in the host because it changes what a client is generated with. The compiler then reports a client that reads a masked member as though it were always there, such as `row.BankAccount.Length`: a warning in C#, and an error in [TypeScript](typescript.md), whose generated model types a masked string as `string | null`.

A value type has to be generated as another type to hold the null, so marking one changes the [schema stamp](schema-versioning.md). Marking a string, a `byte[]`, a navigation or a collection does not, since each can already be null or empty. A client deployed before a string was marked still reads its nulls, and is not reported as stale. It gets the nullable type, and what the compiler has to say about it, when it is next generated from the new model.

The server's [introspection](introspection.md) says which members are masked, so anyone who can read that document learns that a policy applies to the member. It does not say who the policy shows the member to, or on which rows.


## Writing a mask policy

<!-- snippet: maskPolicyInterface -->
<a id='snippet-maskPolicyInterface'></a>
```cs
public interface IMaskPolicy<TEntity>
{
    Expression<Func<TEntity, bool>> Visible(ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/IMaskPolicy.cs#L23-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-maskPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Visible` returns an expression that is true on the rows where the caller may read the members the policy decides. The expression is read against the row in the database, so it costs a `CASE` in the statement and no round trip:

<!-- snippet: maskPolicy -->
<a id='snippet-maskPolicy'></a>
```cs
public sealed class PayPolicy :
    IMaskPolicy<Engagement>
{
    // A caller with no desk reads no pay at all; one with a desk reads the pay of its own agency's
    // engagements, the agency captured into the expression so it is bound for this call.
    public Expression<Func<Engagement, bool>> Visible(ScryPolicyContext context)
    {
        if (context.Services.GetService<PayDesk>() is not { } desk)
        {
            return _ => false;
        }

        var agency = desk.Agency;
        return _ => _.Agency == agency;
    }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L351-L368' title='Snippet source file'>snippet source</a> | <a href='#snippet-maskPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The policy is asked once per call, with the caller's [context](policies.md#writing-a-policy), however many members it decides and however many rows the query reads. A rule about the caller alone returns `_ => true` or `_ => false`. A rule about the row reads its columns. A rule that needs another table reads it through a set captured from `context.Db`, which the database runs as a subquery. Every value the expression captures is bound as a parameter, so two callers share one statement and no caller's grant is spelled into the SQL.

A mask **fails closed**. Where the database cannot say the condition is true, such as a comparison with a null, the member is hidden.

The policy is taken from the request's services if it is registered there, and constructed otherwise, as a [row policy](policies.md#instantiation) is; a policy that can be neither refuses to start. A [live query](live-queries.md) is one call per run, so a mask is decided again on every run, and a grant given or taken away shows on the next one.


## Attaching the policy

`[Masked<TPolicy>]` names the policy in the model. A mask policy reads the caller, so it usually lives in the server. A model that cannot reference it marks the member with a bare `[Masked]`:

```cs
[Masked]
public int Grade { get; set; }
```

The host then attaches the policy in code. A policy attached in code also replaces one the attribute names:

<!-- snippet: addMaskPolicy -->
<a id='snippet-addMaskPolicy'></a>
```cs
options.AddMaskPolicy<Engagement, OpenGradePolicy>(_ => _.Grade);
```
<sup><a href='/src/Scry.Tests/MaskTests.cs#L392-L394' title='Snippet source file'>snippet source</a> | <a href='#snippet-addMaskPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

One registration may name several members. It applies to the type it names and to every type deriving from it, the nearest registration winning. A member marked with no policy, by either route, is refused at startup rather than shown or hidden by default.

A host can choose the policy of a member the model marks, and cannot mask one the model does not. Naming an unmarked member is refused at startup: a client is generated from the model alone, and only the marking generates it with room for the null.


## Every read is masked

The member is masked where it is read, not where it is returned. In the test model, `PayPolicy` shows a caller at the Acme desk the pay of Acme's engagements only. Grace works for another agency at a rate of 95, so this caller may not read her rate:

<!-- snippet: maskedWhere -->
<a id='snippet-maskedWhere'></a>
```cs
var names = await Engagements(context, Desk("Acme"))
    .Where(_ => _.Rate > 90)
    .Select(_ => new {_.Name})
    .ToListAsync();
```
<sup><a href='/src/Scry.Tests/MaskTests.cs#L107-L112' title='Snippet source file'>snippet source</a> | <a href='#snippet-maskedWhere' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The query returns Ada and not Grace. The filter reads the null her rate reads as, not the column. The same holds for an ordering (a hidden row sorts as a null), a group key, a join key, a membership test, and every aggregate: a `Sum` adds only what the caller may read, and a `Count` of a hidden collection is zero. A refusal reason that [shows a member of its row](command-policies.md#showing-the-rows-own-values) reads it the same way: where the value is hidden, the reason shows nothing in its place, and the row is refused all the same.

Masking only the returned value would leave the member readable a bit at a time: a filter on it, run once per guess, answers the question the masked value was hiding. Because every read of the member is rebound in one place, there is no position a query can name it in that skips the mask.


## What cannot be masked

Each of these is refused at startup, with a message that says what to do instead:

- **A key.** A row is told apart by its key, and paging, attachments, commands and the disclosure record all read it. Mask the members it identifies instead.
- **An [attachment](attachments.md).** No query reads an attachment's value, so there is nothing to mask; its attachment policy decides who may fetch it.
- **A [`[QueryableComplex]`](annotations.md#queryablecomplex) member.** It is a value the row holds rather than a row of its own. Mask the members of the complex type that need it.
- **A policy for another type.** A mask policy is written against the type declaring the member, or one of its bases.

So is a marking or registration that cannot take effect:

- a member carrying `[Masked]` twice, in either form;
- a marked member with no policy, by either route;
- an `AddMaskPolicy` naming no member, a type that is not opted in, a member no query reads, or a member the model does not mark;
- a policy that neither the request's services nor a parameterless constructor can build.


## What masking changes

- **Paging.** A page ordered by a masked member is paged by offset, with no [cursor](paging.md#the-seek-safe-rule): the member reads as null wherever it is hidden, whatever its column says, so two callers can see two orders, and one caller two before and after a grant.
- **Caching.** What a query reads of a masked member depends on who asked, and its URL does not say who that was. Any source that can reach one makes [`CacheScope`](caching.md#when-cachescope-is-required) required where `QueryFreshness` is set.
- **The disclosure audit.** The [record](disclosure-audit.md) holds what was sent, so a hidden value is recorded as the null the caller received. A row reached through a masked navigation is named only on the rows where it was shown.
- **Indexes.** A filter on a masked member filters on the `CASE` that reads it, which an index on the column cannot serve. Filter on a member that is not masked where the plan matters.
