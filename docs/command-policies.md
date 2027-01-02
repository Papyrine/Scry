# Command policies

The server checks every [command](commands.md) before anything runs, however the client produced it. This page covers the checks a host writes: the policies that decide who may send a command and against which rows, the reasons a refusal gives, the errors a payload can be answered with, and the switch that makes a server take no commands for a while.

A command with no policy, no validator and no DataAnnotations is allowed for every caller who can reach the endpoint.


## The order of the checks

The server that receives a command runs these checks in order. The first one that refuses ends it, so a refusal means nothing ran. The flowchart shows each check with the status its refusal is answered with, and how both clients report it: they throw, or they return a `Failed` outcome.

```mermaid
flowchart TD
    B{"Sent as application/json, or as<br/>multipart/mixed with files,<br/>within MaxCommandBytes,<br/>and valid JSON?"}
    B -- No --> B1["415, 413 or 400<br/>throws"]
    B -- Yes --> K{"A request version and a command<br/>this server knows and serves?"}
    K -- No --> K1["400<br/>throws"]
    K -- Yes --> R{"Is the server read-only<br/>for this command?"}
    R -- Yes --> R1["409 ReadOnly<br/>Failed"]
    R -- No --> L{"Room under MaxPendingCommands<br/>and MaxPendingCommandsPerCaller?"}
    L -- No --> L1["503, or 429 for the caller's limit<br/>throws"]
    L -- Yes --> C{"Does the caller-wide rule<br/>allow this caller?"}
    C -- No --> C1["403<br/>throws"]
    C -- Yes --> D{"Does the payload bind, and<br/>pass its DataAnnotations?"}
    D -- "Does not bind" --> D1["400<br/>throws"]
    D -- "Breaks a rule" --> D2["400 InvalidPayload<br/>Failed"]
    D -- Yes --> T{"Targeted: is the row there,<br/>and does its row rule allow it?"}
    T -- No --> T1["404, or 409 Refused<br/>with a reason<br/>Failed"]
    T -- "Yes, or not targeted" --> P{"Does the payload rule<br/>allow it?"}
    P -- No --> P1["403<br/>throws"]
    P -- Yes --> V{"Do the validators<br/>find no error?"}
    V -- No --> V1["400 InvalidPayload<br/>Failed"]
    V -- Yes --> I{"Is the id one not sent before,<br/>and is there still room?"}
    I -- No --> I1["400, 503 or 429<br/>throws"]
    I -- Yes --> A{"Accepted. Does a<br/>dispatcher claim it?"}
    A -- Yes --> Bus["Handed to that dispatcher,<br/>for a bus"]
    A -- No --> H["Run by its<br/>in-process handler"]
```

The same checks, with the code each refusal carries:

| Step | Check | Refused with | Both clients |
| --- | --- | --- | --- |
| 1 | The body is sent as `application/json`, or as `multipart/mixed` for a command carrying [files](commands.md#files); the command is no larger than `MaxCommandBytes`, and is valid JSON | `415` `UnsupportedMedia`, `413` `PayloadTooLarge`, or `400` `WireFormat` | throw |
| 2 | The request's version is one this server supports, and the command is one it knows and serves | `400` `Validation` | throw |
| 3 | The server's [read-only switch](#a-server-that-takes-no-commands), the same for every caller | `409` `ReadOnly` | return `Failed` |
| 4 | There is room: `MaxPendingCommands`, and `MaxPendingCommandsPerCaller` for this caller ([options](commands.md#turning-commands-on)) | `503` or `429` `CommandLimit` | throw |
| 5 | The caller-wide rule (`Allow` or `Refuse`), before the payload is read | `403` `Forbidden` | throw |
| 6 | The payload is bound into the server's class, and every file it describes was sent with it | `400` `Validation` | throw |
| 7 | What the payload says of each file is within the file's `[CommandFile]`, and the payload passes its [DataAnnotations](#dataannotations): on its properties, and then on the class | `400` `InvalidPayload` | return `Failed` |
| 8 | The target is found, and passes its row rule | `404` `NotFound`, or `409` `Refused` | return `Failed` |
| 9 | The [payload rule](#deciding-from-the-payload) | `403` `Forbidden` | throw |
| 10 | The command's [validators](#saying-what-was-wrong) | `400` `InvalidPayload` | return `Failed` |
| 11 | The command's id is not one already sent, and there is still room (asked again, since another command may have taken the last place since step 4) | `400` `Validation`, or `503` or `429` `CommandLimit` | throw |
| 12 | The command is accepted, and handed to the first [dispatcher](commands.md#over-a-message-bus) that claims it, or else to its in-process handler, which runs in the request | | |

A command's files are read by its handler, so all twelve steps are over before one is. A policy, a validator and a rule on the command's class see what the sender says of a file (its name, content type and length) and cannot open it.

A refusal the clients return as a `Failed` outcome is one a person can act on: the row is gone or refused, the server is read-only, or what they typed is invalid. Every other refusal is something only a developer can act on, and throws (see [Outcomes](commands.md#outcomes)). A sender that has already stopped waiting, because it cancelled or its wait ran out, has nobody to throw to, and is told any refusal as a `Failed` outcome on the pending command. Where the request's schema stamp differs from the server's, a `Validation` refusal is coded `StaleClient` instead. [Status codes](wire-format.md#status-codes) lists every status the endpoints answer with.

On a [message bus](commands.md#over-a-message-bus), all of this runs on the server that received the command, before it is handed to the bus. Where the host runs commands in [a transaction](commands.md#a-transaction-around-a-command), all of it runs inside that transaction, and a refusal rolls it back.


## Writing a policy

A policy decides who may send a command, and for a targeted command, against which rows:

<!-- snippet: commandPolicyInterface -->
<a id='snippet-commandPolicyInterface'></a>
```cs
public interface ICommandPolicy<TCommand>
{
    bool Allow(ScryPolicyContext context);
}

/// <summary>
/// Decides, for a targeted command, which rows of <typeparamref name="TEntity"/> a caller may send it
/// against — as an expression, so it runs in the database: as the check a command's row has to pass,
/// and as the <c>Can{Command}</c> member a query reads per row.
/// </summary>
/// <remarks>
/// Composed with the target's own row policies rather than instead of them: a row the caller cannot
/// read is not one they can send a command against, whatever this answers.
/// </remarks>
public interface ICommandPolicy<TCommand, TEntity> :
    ICommandPolicy<TCommand>
{
    Expression<Func<TEntity, bool>> Rows(ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/ICommandPolicy.cs#L15-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Allow` decides the whole command for the caller. A refusal returns `403` carrying `ScryOptions.DefaultRefusal` ("Not permitted."), the same line the facade's `WhyNot*` property shows, and the facade's `Can*` property reads `false`. `Rows` decides row by row, as an expression the server composes into SQL. A row it refuses gets exactly the same response as a row that does not exist: the same `404`, whether the row is absent, hidden by the source's row policies, or refused by the command's policy. So a caller probing keys learns nothing about rows it may not see. The row's `Can*` member is computed from `Rows` too.

<!-- snippet: commandPolicy -->
<a id='snippet-commandPolicy'></a>
```cs
/// <summary>
/// Only an inactive employee may be deleted. Checked on every delete sent — a row this refuses is
/// answered exactly as a row that is not there — and computed per row as
/// <c>Employee.CanDeleteEmployee</c>, in the database, for every query that reads it.
/// </summary>
public sealed class DeleteEmployeePolicy :
    ICommandPolicy<DeleteEmployee, Employee>
{
    public bool Allow(ScryPolicyContext context) => true;

    public Expression<Func<Employee, bool>> Rows(ScryPolicyContext context) =>
        _ => !_.Active;
}
```
<sup><a href='/samples/Sample.CommandHandlers/EmployeePolicies.cs#L3-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register a policy with `[Command(Policy = ...)]` or `options.AddCommandPolicy<TCommand, TPolicy>()`. If both are set, `AddCommandPolicy` wins. A policy with constructor dependencies is resolved from the container. A command with no policy is allowed.

### Saying why

A policy that gives reasons implements `ICommandReasons` instead of `ICommandPolicy`:

| Interface | Method | Returns |
| --- | --- | --- |
| `ICommandReasons<TCommand>` | `string? Refuse(ScryPolicyContext context)` | The reason this caller may not send the command, or `null` to allow it. |
| `ICommandReasons<TCommand, TEntity>` | adds `Expression<Func<TEntity, string?>> RefuseRow(ScryPolicyContext context)` | For a targeted command, an expression answering the reason a row is refused, or `null` for a row the caller may send it against. |

Each extends the matching `ICommandPolicy`, and implements its `Allow` and `Rows` for it: `Allow` is `Refuse` answering `null`, and `Rows` is `RefuseRow` answering `null`. So the decision and its reasons cannot disagree. A reason is told only about a row the caller can read: a row the target's own row policies hide is answered exactly as a row that does not exist, whatever `RefuseRow` says.

<!-- snippet: commandReasons -->
<a id='snippet-commandReasons'></a>
```cs
public sealed partial class CloseShiftPolicy :
    ICommandReasons<CloseShift, Shift>
{
    public const string Shut = "Shifts are closed by the rota today.";
    public const string PastMidnight = "It runs past midnight.";
    public const string Unnamed = "It has no name.";

    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<CommandGate>()?.Open ?? true)
        {
            return null;
        }

        return Shut;
    }

    // One reason a literal, the other a local the policy worked out first: both are values the row
    // cannot have written.
    public Expression<Func<Shift, string?>> RefuseRow(ScryPolicyContext context)
    {
        var unnamed = Unnamed;
        return _ => _.Name == "Late" ? PastMidnight : _.Name == "" ? unnamed : null;
    }

}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1015-L1042' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandReasons' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Refuse` is the caller-wide rule. Its reason is the `403`'s message and appears in the capabilities response, and every row's `WhyNot*` member reads it too. `RefuseRow` is the per-row rule. It is computed in the database like `Rows`, and it is what the row's `WhyNot*` member reads.

Sending a command against a row that `RefuseRow` refuses is answered differently from a plain policy's `404`. The caller can already read the row, and its `WhyNot*` member already says why, so the server answers `409` with the code `Refused` and the reason: the one the row's `WhyNot*` member reads, under the same masks. Where the policy's reasons can show a member of the row and the [disclosure audit](disclosure-audit.md) is on, the refusal is put on record, naming the row, before the `409` is sent. Both clients return a `Failed` outcome carrying the reason, as for a target that is gone: the row changed after the screen enabled the button. A row that does not exist, or that the source's row policies hide, still gets the one `404`, because the target is read through the source's row policies first. A plain `ICommandPolicy` answers `404` for every row it refuses.

The expression may read the row to choose between reasons. The reason it returns must take one of these forms:

- a string literal, or a value the policy worked out before writing the expression (a captured local);
- a choice between reasons with `?:`;
- reasons joined with `+` or `string.Concat`;
- a list made with `ScryReasons.List`;
- as a piece of a joined reason, a string member of the row the reason is about.

Anything else is refused when the policy is first asked, and at startup where the server probes its policies (`ProbePoliciedNavigations`). That includes a method called on a member (`_.Name.ToUpper()`), a member read through a navigation (`_.Owner.Name`), and a member that is not a string. Every literal is bound as a SQL parameter, like the row condition's own literals.


#### Listing what is missing

A reason often lists what stands in the way. `ScryReasons.List` takes a prefix, a separator and the items. Each item is a reason of its own, usually a phrase chosen by a condition. The list joins the items that are not null and answers null where every item is, so a row with nothing to list is not refused for it:

<!-- snippet: rowBuiltReasons -->
<a id='snippet-rowBuiltReasons'></a>
```cs
public sealed class SubmitReportPolicy :
    ICommandReasons<SubmitReport, Report>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Report, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Submitted
            ? "'" + _.Title + "' has been submitted already."
            : ScryReasons.List(
                "Complete the following before submitting: ",
                ", ",
                _.Scope == null ? "Scope" : null,
                _.CurrentState == null ? "Current state" : null,
                _.Outlook == null ? "Outlook" : null);
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1085-L1102' title='Snippet source file'>snippet source</a> | <a href='#snippet-rowBuiltReasons' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A report with no scope and no outlook reads `Complete the following before submitting: Scope, Outlook`. The database writes the list out item by item, so it is computed with the row like any other member. The items must be written in the call: an array made before the expression is refused, because the server could not see each item.


#### Showing the row's own values

The first reason above shows the report's title: `'Q3 delivery' has been submitted already.` A reason is only ever shown on a row the caller can read, so a member that a query of that row could return tells the caller nothing new. The server reads such a member the way a query would read it, not the way the policy wrote it:

- **The allow-list applies.** A member the model hides with `[QueryIgnore]` fails the call with a `500`, since the mistake is the policy's. The startup probe names the member.
- **Masks apply.** A [masked](masking.md) member is read under its mask, so a caller the mask hides it from sees nothing where the value would be and the rest of the reason as written.
- **The disclosure audit records it.** With the [audit](disclosure-audit.md) on, a query reading the refusal is recorded as returning the member it shows.

Only the row's own members can be shown. A navigation could reach a row the caller may not see. And a member is shown only as a piece of a joined reason, never as a reason of its own (`_ => _.Note` is refused). A joined reason is never null, so whether a row is refused cannot turn on a value its mask hides.


#### A check per step

`Can*` and `WhyNot*` are decided per row of the command's target, and a command targets one row. Some rules are about a step within a row. Take a report cleared level by level, where stamping a level is refused with `'Director' is already stamped`, or with `Clearance stamps are collected in order — the next level is 'Deputy'`. A reason on the report cannot say which level it means.

Model the steps as rows instead. Map an entity with a key to a view of report × level (EF's `ToView`, with `HasKey` over both columns), mark it `[Queryable]`, and give each row the level's title, whether it is stamped, and the title of the next level to stamp. Target the stamp command at that entity: its payload carries both key values, and each step row reads its own `CanStampClearance`. The reasons then read the step row's own members, which the rules above allow:

```cs
_ => _.Stamped
    ? "'" + _.Title + "' is already stamped."
    : _.Title != _.Next
        ? "Clearance stamps are collected in order — the next level is '" + _.Next + "'."
        : null
```

### Deciding from the payload

Some rules depend on what the command carries: a caller may add members only to the groups they belong to, or a name must not already be taken. A policy decides these by implementing `ICommandPayloadPolicy`, which is handed the bound command:

<!-- snippet: commandPayloadPolicyInterface -->
<a id='snippet-commandPayloadPolicyInterface'></a>
```cs
public interface ICommandPayloadPolicy<TCommand>
{
    ValueTask<string?> Refuse(TCommand command, ScryPolicyContext context, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/ICommandPolicy.cs#L107-L112' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPayloadPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: commandPayloadPolicy -->
<a id='snippet-commandPayloadPolicy'></a>
```cs
public sealed class CreateShiftPolicy :
    ICommandPayloadPolicy<CreateShift>
{
    public async ValueTask<string?> Refuse(CreateShift command, ScryPolicyContext context, Cancel cancel)
    {
        var name = command.Name;
        var taken = await EntityFrameworkQueryableExtensions.AnyAsync(
            context.Db.Set<Shift>(),
            _ => _.Name == name,
            cancel);
        if (taken)
        {
            return $"A shift is already named '{name}'.";
        }

        return null;
    }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1191-L1210' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPayloadPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It returns `null` to allow the command, or a reason to refuse it. A refusal is a `403` carrying the reason, audited as a denial. The command is registered the same way as any other policy, and one policy type may implement this alongside `ICommandPolicy` or `ICommandReasons`. `options.AddCommandPayloadPolicy<TCommand, TPolicy>()` attaches a policy that implements only this.

It is the last check about the caller (step 9 of [the order](#the-order-of-the-checks)), so a payload rule only ever sees a target the caller may act on, and a refusal means nothing ran. That matters most on a [message bus](commands.md#over-a-message-bus), where the handler runs on a node that does not have the caller's identity: a permission that depends on the payload is decided here, not in the handler.

Unlike the other rules it is asynchronous, because it runs only when a command is sent, never inside a query, so it is free to read the database through `context.Db`. That is also why no `Can*` or `WhyNot*` reflects it: they are worked out before there is any payload, so they stay advisory.


## Saying what was wrong

A form wants more than one message. It wants each problem beside the field it is about, and every problem at once rather than one per attempt. A command can answer with a list of `CommandError`s, each holding a message and, where it is about one value the sender set, the payload member it names and the element of a list member:

<!-- snippet: wireCommandError -->
<a id='snippet-wireCommandError'></a>
```cs
public sealed record CommandError(string Message)
{
    /// <summary>
    /// The payload member the error is about, by the name introspection gives it — the command class's
    /// own property name — or null for an error about the command as a whole.
    /// </summary>
    public string? Member { get; init; }

    /// <summary>
    /// The element of a list <see cref="Member"/> the error is about, counted from zero, or null for an
    /// error about the member as a whole.
    /// </summary>
    public int? Index { get; init; }
}
```
<sup><a href='/src/Scry.Wire/CommandError.cs#L14-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-wireCommandError' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Errors come from three places: the command class's [DataAnnotations](#dataannotations), its [validators](#validators), which can be written with [FluentValidation](#fluentvalidation), and its [handler](#handlers).

### DataAnnotations

A command class can carry its own rules: attributes on its properties, attributes on the class, and an `IValidatableObject` of its own:

<!-- snippet: commandDataAnnotations -->
<a id='snippet-commandDataAnnotations'></a>
```cs
[Command(Result = typeof(ShiftCreated), Policy = typeof(CreateShiftPolicy))]
public class CreateShift :
    IValidatableObject
{
    [StringLength(40, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public Date Day { get; set; }
    public List<Perks> Perks { get; set; } = [];

    // Asked once every attribute has passed.
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Perks.Distinct().Count() < Perks.Count)
        {
            yield return new("A perk is listed once.", [nameof(Perks)]);
        }
    }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1128-L1148' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandDataAnnotations' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- A rule on a property is an error about that property. A property behind `[CommandIgnore]` is not asked, since the server fills it later.
- Where every property is valid, the attributes on the class are asked, and where those pass, `IValidatableObject`. The error is about each member the `ValidationResult` names, with `Perks[1]` naming one element of a list, or about the command as a whole where it names none. A name that is not in the payload is a mistake in the server, and fails the request.
- The asynchronous forms, `AsyncValidationAttribute` and `IAsyncValidatableObject`, are awaited.
- These rules are given no services. They are asked before the command's target is found and before its payload policy (step 7 of [the order](#the-order-of-the-checks)), so a rule that reads the database goes in a [validator](#validators).
- A rule about a [file](commands.md#files) is given its name, content type and length. A result naming the file's property is an error about that property. Opening the file throws, which fails the request.

### Validators

A rule the attributes cannot say, such as a day already full, goes in an `ICommandValidator<TCommand>`:

<!-- snippet: commandValidatorInterface -->
<a id='snippet-commandValidatorInterface'></a>
```cs
public interface ICommandValidator<TCommand>
{
    ValueTask Validate(TCommand command, ScryCommandErrors<TCommand> errors, ScryPolicyContext context, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/ICommandValidator.cs#L23-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandValidatorInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: commandValidator -->
<a id='snippet-commandValidator'></a>
```cs
public sealed class CreateShiftValidator :
    ICommandValidator<CreateShift>
{
    public async ValueTask Validate(CreateShift command, ScryCommandErrors<CreateShift> errors, ScryPolicyContext context, Cancel cancel)
    {
        if (command.Day.DayOfWeek == DayOfWeek.Sunday)
        {
            errors.Add(_ => _.Day, "No shift is worked on a Sunday.");
        }

        for (var index = 0; index < command.Perks.Count; index++)
        {
            if (command.Perks[index] == Perks.None &&
                command.Perks.Count > 1)
            {
                errors.Add(_ => _.Perks, index, "'None' cannot be listed beside other perks.");
            }
        }

        var day = command.Day;
        var full = await EntityFrameworkQueryableExtensions.CountAsync(
            context.Db.Set<Shift>(),
            _ => _.Day == day,
            cancel) >= 3;
        if (full)
        {
            errors.Add("That day already has every shift it can take.");
        }
    }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1154-L1185' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`errors.Add` names a member by expression, so a rename in the model is a compile error. It takes an index for an element of a list member, or no member for an error about the command as a whole. A host registers validators with `AddCommandValidator`, as many per command as it likes:

<!-- snippet: addCommandValidator -->
<a id='snippet-addCommandValidator'></a>
```cs
options => options.AddCommandValidator<CreateShift, CreateShiftValidator>()
```
<sup><a href='/src/Scry.Tests/CommandErrorTests.cs#L52-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-addCommandValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A validator is asked after the [payload policy](#deciding-from-the-payload) (step 10 of [the order](#the-order-of-the-checks)), so it never tells a refused caller whether a name is taken. Every validator is asked, in the order registered, and the sender hears every error any of them found. It is resolved from the request's services where registered, and constructed otherwise. On a [message bus](commands.md#over-a-message-bus) it runs at the edge, before the command is dispatched.

DataAnnotations failures and validator errors both refuse the command before anything runs: a `400` with the code `InvalidPayload`, whose `error` says every error in one message and whose `errors` lists them. Two errors with the same words, about two elements of a list say, are said once in `error` and listed twice in `errors`.

### FluentValidation

A command's rules can be written as a [FluentValidation](https://docs.fluentvalidation.net) validator instead. The `Scry.Server.FluentValidation` package runs one where a command validator runs, and tells each failure as the same command error:

<!-- snippet: fluentValidator -->
<a id='snippet-fluentValidator'></a>
```cs
public sealed class CreateShiftRules :
    AbstractValidator<CreateShift>
{
    public CreateShiftRules()
    {
        RuleFor(_ => _.Day)
            .Must(_ => _.DayOfWeek != DayOfWeek.Sunday)
            .WithMessage("No shift is worked on a Sunday.");

        RuleForEach(_ => _.Perks)
            .Must((command, perk) => perk != Perks.None || command.Perks.Count == 1)
            .WithMessage("'None' cannot be listed beside other perks.");

        // A rule that reads the database asks Scry for the request it is validating for.
        RuleFor(_ => _)
            .CustomAsync(
                async (command, context, cancel) =>
                {
                    var day = command.Day;
                    var shifts = await EntityFrameworkQueryableExtensions.CountAsync(
                        context.Scry().Db.Set<Shift>(),
                        _ => _.Day == day,
                        cancel);
                    if (shifts >= 3)
                    {
                        context.AddFailure("That day already has every shift it can take.");
                    }
                });
    }
}
```
<sup><a href='/src/Scry.Tests/FluentValidationTests.cs#L163-L194' title='Snippet source file'>snippet source</a> | <a href='#snippet-fluentValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is registered with `AddFluentValidator`, on its own or beside validators of the other kind:

<!-- snippet: addFluentValidatorUse -->
<a id='snippet-addFluentValidatorUse'></a>
```cs
options => options.AddFluentValidator<CreateShift, CreateShiftRules>()
```
<sup><a href='/src/Scry.Tests/FluentValidationTests.cs#L15-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-addFluentValidatorUse' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

How a failure becomes an error:

| The failure's property | The error |
| --- | --- |
| `Day`, from `RuleFor(_ => _.Day)` | About the member `Day`. |
| `Perks[1]`, from `RuleForEach(_ => _.Perks)` | About element 1 of the member `Perks`. |
| None, from `RuleFor(_ => _)` | About the command as a whole. |

- A rule that reads the database asks for the request with `context.Scry()`, inside `MustAsync` or `CustomAsync`. It returns the `ScryPolicyContext` a policy is handed: `Db`, `Services` and the request's headers. A rule about several members that puts its failure beside one of them names it: `context.AddFailure(nameof(CreateShift.Day), "...")`.
- The validator is resolved from the request's services where it is registered there, and constructed with them otherwise, so its constructor can take a clock or a repository either way.
- The validator is always run asynchronously, so asynchronous rules need nothing more.
- A rule about what is said of a [file](commands.md#files), `RuleFor(_ => _.Photo.Length)`, is an error about the property `Photo`. A rule that opens the file fails the request.
- Every rule runs, those inside a `RuleSet` included. FluentValidation by itself runs a set only for a caller that names it, and the sender of a command has no way to.
- Only a failure of severity `Error` refuses the command. A `Warning` or an `Info` is dropped.
- Property names stay as FluentValidation writes them by default. A failure under a name the command class does not declare (a global `PropertyNameResolver` that writes camel case, or an `OverridePropertyName`) is a mistake in the server and fails the request, since an error put beside a guessed field is one the sender cannot act on.
- A null where the payload declares a value never reaches a validator of either kind: binding refuses it first, as a `400` coded `Validation`. So a `NotNull()` on a property the class declares non-nullable never fires.
- The rules that need nothing but the command can run in the client as well: [Sharing rules with the client](#sharing-rules-with-the-client).

[ExtendedFluentValidation](https://github.com/SimonCropp/ExtendedFluentValidation) is a one-line swap: derive from its base class and the validator gains its conventions with no rule written for them.

```cs
public sealed class CreateShiftRules :
    ExtendedValidator<CreateShift>
```

What that adds for a payload is that a string cannot be empty or white space, a `Guid` cannot be empty, and a date cannot be its minimum value (and, where the host turns it on, that a list cannot be empty). Its rule that a non-nullable property is required is the one binding has already enforced.

### Handlers

A handler that finds something wrong once it is running fails the command with the same errors, through `ScryCommandErrors<TCommand>` and `ThrowIfAny`:

<!-- snippet: handlerCommandErrors -->
<a id='snippet-handlerCommandErrors'></a>
```cs
var errors = new ScryCommandErrors<CreateShift>();
errors.Add(_ => _.Name, "That name is kept for the night roster.");
errors.Add("Shifts are booked through the rota this week.");
errors.ThrowIfAny();
```
<sup><a href='/src/Scry.Tests/CommandErrorTests.cs#L154-L159' title='Snippet source file'>snippet source</a> | <a href='#snippet-handlerCommandErrors' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ThrowIfAny` throws a `ScryCommandException` carrying the errors, whose message is the errors' own messages unless one is given. `new ScryCommandException(message, errors)` does the same directly. The command fails, and its receipt carries the errors beside `error`. A worker on a [message bus](commands.md#over-a-message-bus) cannot report errors: a handler that throws there is retried as far as the bus is set to retry, and one that exhausts its retries fails with the fixed message.

### What the client sees

Both clients return a `Failed` outcome for an `InvalidPayload` refusal instead of throwing, as they do for a target that is gone. It is what a person typed, so it is an outcome to show.

- In C#, `outcome.Errors` lists them, each naming its member by the generated class's property name, so `error.Member == nameof(CreateShift.Name)`. `outcome.Error` still says everything in one message.
- In [TypeScript](typescript.md), `outcome.errors` lists them, each naming its member by the key the payload is written with: `name`, not `Name`.

### Sharing rules with the client

The server asks every rule of every command, whoever sent it, so a client needs none of them. A form is better for having some, though, since it can answer before anything is sent. The rules that need nothing but the command can be in one source file, compiled into both projects.

That works because a generated command class has the same name and property names as the server's. The file names neither namespace:

<!-- snippet: sharedRules -->
<a id='snippet-sharedRules'></a>
```cs
/// <summary>
/// The rules about a hire that need nothing but the hire. Compiled into the client and into the server,
/// and each project's global using says which <c>CreateEmployee</c> is meant: the one generated into
/// <c>Scry.Generated</c>, or the model's.
/// </summary>
class CreateEmployeeRules :
    AbstractValidator<CreateEmployee>
{
    public CreateEmployeeRules() =>
        RuleFor(_ => _.Name)
            .NotEmpty()
            .WithMessage("Say who to hire.");
}
```
<sup><a href='/samples/Shared/CreateEmployeeRules.cs#L3-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-sharedRules' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each project says which class is meant with a global using: `global using Scry.Generated;` in the client, and the model's own namespace in the server. Both link the file. This is the client's side, in its project file:

<!-- snippet: sharedRulesLink -->
<a id='snippet-sharedRulesLink'></a>
```csproj
<!-- Rules the server has too, compiled here against the generated command. -->
<ItemGroup>
  <PackageReference Include="FluentValidation" />
  <Compile Include="..\Shared\CreateEmployeeRules.cs" Link="CreateEmployeeRules.cs" />
</ItemGroup>
```
<sup><a href='/samples/Sample.WebClient/Sample.WebClient.csproj#L25-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-sharedRulesLink' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server's validator includes the shared rules and adds those only the server can ask. It is registered with `AddFluentValidator` like any other:

<!-- snippet: sharedRulesServer -->
<a id='snippet-sharedRulesServer'></a>
```cs
/// <summary>
/// What the server asks of a hire: the rules the client has too, and one that needs the database, which
/// only the server has.
/// </summary>
public sealed class CreateEmployeeValidator :
    AbstractValidator<CreateEmployee>
{
    public CreateEmployeeValidator()
    {
        Include(new CreateEmployeeRules());

        RuleFor(_ => _.DepartmentId)
            .MustAsync((command, id, context, cancel) =>
                context.Scry().Db.Set<Department>().AnyAsync(_ => _.Id == id, cancel))
            .WithMessage("There is no such department.");
    }
}
```
<sup><a href='/samples/Sample.CommandHandlers/CreateEmployeeValidator.cs#L5-L23' title='Snippet source file'>snippet source</a> | <a href='#snippet-sharedRulesServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry asks none of these rules in the client, so the page asks them itself before it sends:

<!-- snippet: sharedRulesClient -->
<a id='snippet-sharedRulesClient'></a>
```cs
// The rules the server will ask too, asked here first so that a hire they refuse is never sent.
bool Passes(CreateEmployee hire)
{
    var result = new CreateEmployeeRules().Validate(hire);
    hireErrors = [.. result.Errors.Select(_ => _.ErrorMessage)];
    return result.IsValid;
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L96-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-sharedRulesClient' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The file a rule is in is what says where it runs, and nothing else marks it. A rule that reads the request with `context.Scry()` cannot be put in the shared file by mistake, because a client has no such method and would not compile.

- Passing in the client settles nothing. The server asks the same rules again, and its answer is the one that counts.
- A failure names the same property on both sides, so a form can place either. An element of a list is `Items[1]` in the client's own failure, and the member `Items` with the index 1 in an error from the server.
- Everything in the shared file is part of the client, where anyone can read it. A rule that gives something away stays in the server's validator.
- Attributes and `IValidatableObject` on the server's class are not generated into the client, except what `[CommandFile]` says of a [file](commands.md#files), which the client checks by itself. A rule both are to ask goes in the shared file. The server asks a class's own rules first and a validator only once they pass, so a rule written in both places is told there in the attribute's words.
- A client's plain `Validate` skips the rules inside a `RuleSet`, which the server always runs. Leave sets out of the shared file, or have the client ask for them with `IncludeAllRuleSets()`.
- A command renamed with `[Command(Name = ...)]` is generated under that name, so the server needs an alias to the name in the shared file: `global using CreateEmployee = Sample.Model.HireEmployee;`. A list is an `IReadOnlyList<T>` in the generated class, so a shared rule uses what that has too (`Count`, not `Exists`). A file is a `ScryUpload` there and a `ScryFile` in the server, and a shared rule can read the `Name`, `ContentType` and `Length` both have.
- The TypeScript client cannot run C# rules. It shows what the server answers.

Nothing here depends on FluentValidation. A static class of checks over the command, shared in the same way, can be called from an `ICommandValidator<TCommand>` and from the client.

### What an error may say

An error names a member the sender set, or none. The server checks every error before sending it. An error naming a property behind `[CommandIgnore]`, a property that is not in the payload, or an element of a member that is not a list is a mistake in the server. The command then fails with the fixed message, and the real reason goes to the audit trail, as for any other exception a handler throws. Each message is cut to `ScryCommandException.MaxMessageLength` (1,024 characters), and the list to the first `ScryCommandException.MaxErrors` (100). Messages are host text, shown as written, so they say nothing the host did not choose to say.


## A server that takes no commands

A site is sometimes made read-only for a while: during a publication, a migration, the end of a reporting period. One switch stops every command, says why to every caller, and lets through the few commands that must still run, such as the one that turns the switch off. A host attaches an `IReadOnlyPolicy`:

<!-- snippet: readOnlyPolicyInterface -->
<a id='snippet-readOnlyPolicyInterface'></a>
```cs
public interface IReadOnlyPolicy
{
    string? ReadOnly(ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/IReadOnlyPolicy.cs#L21-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-readOnlyPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It returns `null` while the server takes commands, and otherwise the reason it does not, which every caller is shown:

<!-- snippet: readOnlyPolicy -->
<a id='snippet-readOnlyPolicy'></a>
```cs
public sealed class RotaFreezePolicy :
    IReadOnlyPolicy
{
    public string? ReadOnly(ScryPolicyContext context) =>
        context.Services.GetService<RotaFreeze>()?.Reason;
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L875-L882' title='Snippet source file'>snippet source</a> | <a href='#snippet-readOnlyPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: useReadOnlyPolicy -->
<a id='snippet-useReadOnlyPolicy'></a>
```cs
options => options.UseReadOnlyPolicy<RotaFreezePolicy>()
```
<sup><a href='/src/Scry.Tests/ReadOnlyTests.cs#L19-L21' title='Snippet source file'>snippet source</a> | <a href='#snippet-useReadOnlyPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A command the switch is not about is marked `WhileReadOnly`, and is decided by its own rules as at any other time:

<!-- snippet: whileReadOnly -->
<a id='snippet-whileReadOnly'></a>
```cs
[Command(WhileReadOnly = true)]
public class ThawRota;
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L885-L888' title='Snippet source file'>snippet source</a> | <a href='#snippet-whileReadOnly' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

While the policy returns a reason:

- **Every other command is refused with it**: a `409` with the code `ReadOnly`. It is asked before anything about the caller or the command: before the command's own policy and before the payload is read, so a caller is told nothing but what every caller is told. Nothing runs.
- **Capabilities report the reason.** The capabilities response lists each such command as refused with the reason, and carries the reason for the server as a whole as `readOnly`. Every row's `Can{Command}` reads `false` and its `WhyNot{Command}` the reason, whatever the command's own policy would have said.
- **Queries are answered as at any other time.** A command is the only way to write through Scry. The switch does not affect a [capability](capabilities.md). Its policy decides it as before.

Both clients return a `Failed` outcome carrying the reason for a `ReadOnly` refusal, as they do for a target that is gone: the switch was turned on after the screen enabled the button, which is a race the person lost. The client then reads what the caller may do again. `client.ReadOnly` in C#, and `commands.readOnly` in [TypeScript](typescript.md), say why for the server as a whole, for a banner, and are `null` while it takes commands. `CapabilitiesChanged` is raised when that reason changes.

The policy is asked once per call that needs it: once for a command sent, once for each capabilities request, and once for a query however many rows and capabilities it reads. It is synchronous, as every rule a query composes is. A host that keeps the switch in the database reads it through `context.Db`, once per call, or keeps it somewhere quicker to ask.

A few things follow from what it is:

- A command already accepted runs to its end. The switch decides what is accepted, not what is running.
- On a [message bus](commands.md#over-a-message-bus) the switch is asked at the edge, where the command arrives, as the other rules are.
- A [live query](live-queries.md) reading a capability hears of the switch at its next run. A host that turns it on or off through a command calls `Changes.NotifyAll()` on the processor, so every live query runs again.
- The policy may answer by who is asking, as any policy may, so a capability it decides is caller-dependent: a host answering conditionally (`QueryFreshness`) sets `CacheScope`, as for any command policy.
