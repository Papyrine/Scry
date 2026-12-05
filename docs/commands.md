# Commands

A command is a write, in the service-bus sense: a message class that the client sends and the server validates, authorizes and passes on to whatever handles it. Scry queries are read-only by design, so an application built on them writes through commands.

<img src="../samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" border="1" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">

If the server finishes a command within a short window, it returns the outcome at once. If the command takes longer, the server returns `Pending` and later streams the outcome on the same response. So a screen behaves synchronously while the server is idle, and hands the work to a pending-work panel when it is busy. What a command wrote reaches every screen, the sender's and everyone else's, through the [live queries](live-queries.md) that read it. Nothing about the command is pushed to those screens: their live queries run again because the rows they read changed.

The hostile-client model applies to commands as it does to queries. The server binds every command into its own class, through only the properties it allows, and checks it against its own policies, however the client produced it.


## Declaring a command

A command is a class in the model assembly marked with `[Command]`. Its public read-write properties are its payload.

<!-- snippet: commandMessages -->
<a id='snippet-commandMessages'></a>
```cs
/// <summary>Deletes one employee — an inactive one, by the sample's policy.</summary>
[Command(typeof(Employee))]
public class DeleteEmployee
{
    public int Id { get; set; }
}

/// <summary>Renames one employee. A name containing "slow" takes a while, to show a command going pending.</summary>
[Command(typeof(Employee))]
public class RenameEmployee
{
    public int Id { get; set; }

    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";
}

/// <summary>Deactivates or reactivates one employee: what makes a row deletable, and deletable again.</summary>
[Command(typeof(Employee))]
public class SetEmployeeActive
{
    public int Id { get; set; }
    public bool Active { get; set; }
}

/// <summary>Hires an employee, answering with the new row's id.</summary>
[Command(Result = typeof(EmployeeCreated))]
public class CreateEmployee
{
    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public int DepartmentId { get; set; }
    public Status Status { get; set; }
}

public class EmployeeCreated
{
    public int Id { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L3-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandMessages' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- `[Command(typeof(Employee))]` targets a row: the command acts on one `Employee`, and carries its key in a property named after the key member (`Id`) or as `{Target}{Key}` (`EmployeeId`). The command's policy decides row by row against the target, and the server reports the target as changed when the command completes.
- `[Command]` alone is untargeted: `CreateEmployee` acts on no existing row.
- `Result` names the class the command returns. The client reads it as that type.
- `Name` sets the command's name on the wire, the same way `[Queryable(Name = ...)]` renames a source.
- `IgnoreQueryFilters = true` finds a targeted command's row past the model's query filters, for a restore whose row a soft-delete filter hides. Only the filters the host lets queries lift are lifted. See [Restoring a row](query-filters.md#restoring-a-row).
- `[CommandIgnore]` excludes a property from the payload, so the server can fill it.
- A payload property can be a scalar, an enum declared in the model, one of the [BCL enums](annotations.md#scalars) every client has, `byte[]`, a nullable of any of these, or a list of any of these. DataAnnotations on a property are checked before anything runs.
- A property inherited from a base class in the model assembly, generic or not, is part of the payload in the same way as one the class declares itself. A property inherited from a base class in another assembly is rejected at startup, as it would be for a source ([Inheritance](annotations.md#inheritance)).

An existing message class becomes a command when it is annotated. The sample's `RepriceOrder` was already a message shared by two NServiceBus endpoints, and adding `[Command(typeof(Order))]` was the only change it needed. The model still references nothing but `Scry.Annotations`.

The generator reads `[Command]` from the model DLL the same way it reads `[Queryable]`. It emits one class per command, one per result, and a `ScryCommands` facade, exposed on the generated `ScryQuery` as `Query.Commands`. A command class that a client can construct is emitted with `init` properties, each with the nullability the model declares. A `string?` or `List<string>?` on the server is nullable on the client too, and can be left unset instead of being written as `value!`. A `string` is required and initialized to `null!`. The client never references the server's own class. The nullable annotation on a reference type is not part of the schema stamp, so changing it leaves the stamp as it was. The server does enforce it: an explicit null is refused where the model declares a value.


## Sending one

<!-- snippet: sendCommandApi -->
<a id='snippet-sendCommandApi'></a>
```cs
/// <summary>
/// Sends a command, answering with its outcome where the server decides it within
/// <see cref="CommandWait"/> and otherwise as <see cref="ScryCommandStatus.Pending"/>, listed in
/// <see cref="PendingWork"/> until its outcome arrives on <see cref="ScryCommandOutcome.Completion"/>.
/// </summary>
/// <param name="command">A generated command class, which names the command it is.</param>
/// <param name="cancel">
/// Stops waiting. Before the server has answered it also abandons the request, so the command may
/// or may not have been accepted; after that it never stops the command, which goes on being
/// followed in <see cref="PendingWork"/>.
/// </param>
/// <remarks>
/// Throws for a command the server would not accept — malformed, denied, one too many — as a query
/// the server refuses does: it never ran, so sending it again is safe where the refusal was about
/// the moment rather than the request. A target that was gone by the time the command arrived is
/// not a refusal but a <see cref="ScryCommandStatus.Failed"/> outcome: a race lost to whoever
/// removed it.
/// </remarks>
public Task<ScryCommandOutcome> SendCommandAsync<TCommand>(TCommand command, Cancel cancel = default)
    where TCommand : class =>
    SendCommand(command, cancel);

/// <summary>
/// Sends a command that answers with a result, as <see cref="SendCommandAsync{TCommand}"/> does, with
/// the result typed on <see cref="ScryCommandOutcome{TResult}.Value"/>.
/// </summary>
public async Task<ScryCommandOutcome<TResult>> SendCommandAsync<TCommand, TResult>(TCommand command, Cancel cancel = default)
    where TCommand : class =>
    ScryCommandOutcome<TResult>.From(await SendCommand(command, cancel));
```
<sup><a href='/src/Scry.Client/ScryClient.Commands.cs#L250-L280' title='Snippet source file'>snippet source</a> | <a href='#snippet-sendCommandApi' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

With the generated facade, sending a command is a method call:

<!-- snippet: commandsPageSend -->
<a id='snippet-commandsPageSend'></a>
```cs
Task Delete(EmployeeRow row) =>
    Send(() => Query.Commands
            .DeleteEmployee(
            new()
            {
                Id = row.Id
            }),
        $"Deleted {row.Name}.");

Task Rename(EmployeeRow row) =>
    Send(() => Query.Commands
            .RenameEmployee(
                new()
                {
                    Id = row.Id,
                    Name = renameTo
                }),
        $"Renamed {row.Name} to {renameTo}.");

Task SetActive(EmployeeRow row)
{
    var done = row.Active ? $"Deactivated {row.Name}." : $"Reactivated {row.Name}.";
    return Send(() => Query.Commands
        .SetEmployeeActive(
            new()
            {
                Id = row.Id,
                Active = !row.Active
            }),
        done);
}

// The typed outcome: the new row's id, read off the result the handler answered with.
Task Create()
{
    var name = hireName;
    return Send(
        async () =>
        {
            var hired = await Query.Commands
                .CreateEmployee(
                    new()
                    {
                        Name = name,
                        DepartmentId = 1,
                        Status = Status.FullTime
                    });
            if (hired.Status == ScryCommandStatus.Completed)
            {
                status = $"Hired {name} as #{hired.Value.Id}.";
            }

            return hired;
        },
        done: null);
}

async Task Send(Func<Task<ScryCommandOutcome>> send, string? done)
{
    status = null;
    try
    {
        var outcome = await send();
        status = outcome.Status switch
        {
            ScryCommandStatus.Completed => done ?? status,

            // Still running when the client stopped waiting: the pending-work panel follows it to
            // its end, and the table shows what it wrote when it lands.
            ScryCommandStatus.Pending => $"{outcome.Command} is taking a while. It is in pending work.",
            _ => outcome.Error
        };
    }
    catch (Exception exception)
    {
        // Refused before it ran — malformed, denied, one too many — so nothing was written.
        status = exception.Message;
    }
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L95-L175' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageSend' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Sending a command returns a `ScryCommandOutcome`:

| Status | Means |
| --- | --- |
| `Completed` | Handled. `Result` holds the handler's result, typed on `ScryCommandOutcome<TResult>.Value`. |
| `Failed` | Accepted but not done: the handler refused or failed, or the target was gone by the time the command arrived. The reason is on `Error`. |
| `Pending` | Still being handled when the client stopped waiting. `Completion` completes with the outcome, and until then the command is listed in `PendingWork`. |
| `Unknown` | The connection carrying the command's response ended, and the server either no longer has the outcome or refused to return it when the client asked again (for example, under an expired token). The command may have run. |

A refusal is not an outcome. A command the server does not accept (malformed, denied outright, or one too many) never ran, so sending it throws, as a refused query does: `ScryRequestException` with a code, `ScryPermissionException`, or `ScryStaleClientException`. If the refusal was only about the current moment (`CommandLimit`), it is safe to send the command again.

`EnsureCompleted()` throws for any status other than `Completed`. It suits code whose only response to a failure is to report it.


## What a caller may do

Two values tell a screen whether to enable a button. Both are advisory: the server checks again on every command.

`Query.Commands.CanCreateEmployee` applies to the whole command: whether the command's policy allows this caller at all. It is `false` until the server has responded. The first read starts the request, `Client.Ready` completes when the response has arrived, and `CapabilitiesChanged` is raised when the value changes. A denial refreshes it.

`EmployeeQueryModel.CanDeleteEmployee` applies per row. Every targeted command adds a `bool` member to its target's query model, which the server computes in the database from the command's policy. It behaves like any other member: the default projection includes it, a query can filter, order and group by it, and inside a live query it is computed again on every run. So deactivating a row enables that row's Delete button when the next answer arrives.

Each value has a partner that says why not, for a tooltip beside a disabled button. `Query.Commands.WhyNotCreateEmployee` (`Client.WhyNot(name)`) is read from the same capabilities response. `EmployeeQueryModel.WhyNotDeleteEmployee` is a `string?` member that every targeted command also adds to its target, and it is computed in the same statement as `Can*`. Each is `null` exactly where its `Can*` is `true`. Otherwise it holds the reason the policy gave, or `ScryOptions.DefaultRefusal` (`"Not permitted."`) where the policy gives none. See [Saying why](#saying-why).

The same pair can be declared for something that is not a command, such as opening a screen or pinning a row, with `[Capability]`. See [Capabilities](capabilities.md).

<!-- snippet: commandsPageMarkup -->
<a id='snippet-commandsPageMarkup'></a>
```razor
<form id="create" @onsubmit="Create">
    <input id="create-name" @bind="hireName" placeholder="Name" aria-label="Name to hire"/>
    <button id="create-submit" type="submit" disabled="@(!Query.Commands.CanCreateEmployee)">Hire</button>
</form>
<p>
    <label>Rename to <input id="rename-to" @bind="renameTo" aria-label="Rename to"/></label>
</p>

<table id="employees" data-ready="@Ready">
    <thead>
        <tr><th>Id</th><th>Name</th><th>Active</th><th></th></tr>
    </thead>
    <tbody>
    @foreach (var row in rows)
    {
        <tr data-id="@row.Id">
            <td>@row.Id</td>
            <td class="name">@row.Name</td>
            <td class="active">@ActiveText(row)</td>
            <td class="actions">
                <button class="toggle" @onclick="() => SetActive(row)">@ToggleText(row)</button>
                <button class="rename" disabled="@(!Query.Commands.CanRenameEmployee)" @onclick="() => Rename(row)">Rename</button>
                <button class="delete" disabled="@(!row.CanDeleteEmployee)" @onclick="() => Delete(row)">Delete</button>
            </td>
        </tr>
    }
    </tbody>
</table>
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor#L14-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Handling one

A handler is an ordinary class registered in the container:

<!-- snippet: commandHandlerInterface -->
<a id='snippet-commandHandlerInterface'></a>
```cs
public interface ICommandHandler<in TCommand>
{
    Task Handle(TCommand command, ScryCommandContext context, Cancel cancel);
}

/// <summary>A handler for a command that answers with <typeparamref name="TResult"/>.</summary>
public interface ICommandHandler<in TCommand, TResult>
{
    Task<TResult> Handle(TCommand command, ScryCommandContext context, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/ICommandHandler.cs#L15-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandHandlerInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: slowCommandHandler -->
<a id='snippet-slowCommandHandler'></a>
```cs
/// <summary>
/// Renames an employee. Saved by the pipeline once this returns, through the host's context — and so
/// through its change interceptor, which is what re-asks the live queries that read the name.
/// </summary>
public sealed class RenameEmployeeHandler(SampleContext data, IOptions<SampleCommandOptions> options) :
    ICommandHandler<RenameEmployee>
{
    public async Task Handle(RenameEmployee command, ScryCommandContext context, Cancel cancel)
    {
        // Stands in for work that takes a while: long enough past the sync window that the command is
        // answered as pending, and the client's pending-work panel shows it until it lands.
        if (command.Name.Contains("slow", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(options.Value.SlowDelay, cancel);
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Name = command.Name;
    }
}
```
<sup><a href='/samples/Sample.CommandHandlers/EmployeeHandlers.cs#L22-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-slowCommandHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- The handler runs in its own scope with its own `DbContext`, possibly after the request that sent the command has finished.
- When the handler returns, the pipeline saves the context if anything changed. Set `ScryCommandContext.SaveChanges` to `false` to save differently. A handler that has to save to learn a new row's key, such as a create that returns an id, saves the context itself.
- `ScryCommandException` carries a message that is shown to the client, and may carry errors naming the payload members they are about (see [Saying what was wrong](#saying-what-was-wrong)). Any other exception fails the command with the fixed message "Command execution failed.", and the real exception goes to the [audit trail](observability.md).
- The context comes from the host's own `AddDbContext` registration. So if the host added `ScryChangeInterceptor`, the save makes the live queries that read the written data run again.

The sample registers its handlers and turns commands on with two calls, one on the service collection and one on the Scry options:

<!-- snippet: commandRegistration -->
<a id='snippet-commandRegistration'></a>
```cs
/// <summary>The handlers every sample command needs, and the options they read.</summary>
public static IServiceCollection AddSampleCommandHandlers(this IServiceCollection services, IConfiguration? configuration = null)
{
    var options = services.AddOptions<SampleCommandOptions>();
    if (configuration is not null)
    {
        options.Bind(configuration.GetSection("Sample:Commands"));
    }

    services.AddScoped<ICommandHandler<DeleteEmployee>, DeleteEmployeeHandler>();
    services.AddScoped<ICommandHandler<RenameEmployee>, RenameEmployeeHandler>();
    services.AddScoped<ICommandHandler<SetEmployeeActive>, SetEmployeeActiveHandler>();
    services.AddScoped<ICommandHandler<CreateEmployee, EmployeeCreated>, CreateEmployeeHandler>();
    services.AddScoped<ICommandHandler<RepriceOrder>, RepriceOrderHandler>();

    // A policy with dependencies is resolved rather than constructed, so it is registered.
    services.AddScoped<CreateEmployeePolicy>();
    return services;
}

/// <summary>Commands on, answered at once where they finish within a second, and their policies.</summary>
public static ScryOptions UseSampleCommands(this ScryOptions options)
{
    // Off until a server says how many it will have in flight at once, which is also what maps
    // the routes — as MaxSubscriptions is for live queries.
    options.MaxPendingCommands = 100;
    options.CommandSyncWindow = TimeSpan.FromSeconds(1);
    options.AddCommandPolicy<DeleteEmployee, DeleteEmployeePolicy>();
    options.AddCommandPolicy<CreateEmployee, CreateEmployeePolicy>();
    return options;
}
```
<sup><a href='/samples/Sample.CommandHandlers/SampleCommands.cs#L19-L51' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Policies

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

A policy that gives reasons implements `ICommandReasons` instead of `ICommandPolicy`. It returns a reason, or `null` to allow the command. Its `Allow` and `Rows` are derived from those reasons, so the two cannot disagree:

<!-- snippet: commandReasonsInterface -->
<a id='snippet-commandReasonsInterface'></a>
```cs
public interface ICommandReasons<TCommand> :
    ICommandPolicy<TCommand>
{
    string? Refuse(ScryPolicyContext context);

    bool ICommandPolicy<TCommand>.Allow(ScryPolicyContext context) =>
        Refuse(context) is null;
}

/// <summary>
/// Decides, for a targeted command, which rows of <typeparamref name="TEntity"/> a caller may send it
/// against, and why not each of the others: an expression answering null for a row the caller may send
/// it against, and the reason for one it may not. Run in the database, as the check a command's row has
/// to pass, as the row's <c>Can{Command}</c>, and as its <c>WhyNot{Command}</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ICommandPolicy{TCommand, TEntity}.Rows"/> is this answering null, and is never asked on its
/// own. A reason is told only about a row the caller can read: one the target's own row policies hide is
/// answered exactly as a row that does not exist, whatever this says.
/// </para>
/// <para>
/// A reason is made of string literals and values the policy worked out first, chosen between with
/// <c>?:</c>, joined with <c>+</c>, or listed with <see cref="ScryReasons.List"/>; and, as a piece of a
/// joined reason, a string member of the row — <c>_ => _.Shipped ? "'" + _.Name + "' has shipped" : null</c>.
/// Anything else is refused. What chooses between them may read anything a row condition may. A member
/// a reason shows is read as a query of it would be — allow-listed, under its mask, and recorded by the
/// disclosure audit — and only off the row itself, since a navigation could reach rows the caller may
/// not see.
/// </para>
/// </remarks>
public interface ICommandReasons<TCommand, TEntity> :
    ICommandReasons<TCommand>,
    ICommandPolicy<TCommand, TEntity>
{
    Expression<Func<TEntity, string?>> RefuseRow(ScryPolicyContext context);

    Expression<Func<TEntity, bool>> ICommandPolicy<TCommand, TEntity>.Rows(ScryPolicyContext context)
    {
        var refuse = RefuseRow(context);
        return Expression.Lambda<Func<TEntity, bool>>(RefusalReasons.Absent(refuse.Body), refuse.Parameters);
    }
}
```
<sup><a href='/src/Scry.Server/ICommandPolicy.cs#L47-L91' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandReasonsInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L936-L963' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandReasons' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Refuse` is the caller-wide rule. Its reason is the `403`'s message and appears in the capabilities response, and every row's `WhyNot*` member reads it too. `RefuseRow` is the per-row rule. It is computed in the database like `Rows`, and it is what the row's `WhyNot*` member reads.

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L1006-L1023' title='Snippet source file'>snippet source</a> | <a href='#snippet-rowBuiltReasons' title='Start of snippet'>anchor</a></sup>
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

Model the steps as rows instead. Map an entity with a key to a view of report × level (EF's `ToView`, with `HasKey` over both columns), mark it `[Queryable]`, and give each row the level's title, whether it is stamped, and the title of the next level to stamp. Target the stamp command at that entity: its payload carries both key values, and each step row reads its own `CanStampClearance`. The reasons then read the step row's own members, which the rules above allow: `_ => _.Stamped ? "'" + _.Title + "' is already stamped." : _.Title != _.Next ? "Clearance stamps are collected in order — the next level is '" + _.Next + "'." : null`.

Sending against a row refused this way is answered differently from the plain policy's `404`. The caller can already read the row, and its `WhyNot*` member already says why, so the server answers `409` with the reason (`ScryErrorCode.Refused`). The reason is the one the row's `WhyNot*` member reads, under the same masks. Where the policy's reasons can show a member of the row and the disclosure audit is on, the refusal is put on record, naming the row, before the `409` is sent. The clients treat that as a race lost, a `Failed` outcome carrying the reason, the same as a target that vanished. A row that does not exist, or that the source's row policies hide, still gets the one `404`, because the check runs the source's row policies first. A plain `ICommandPolicy` keeps answering `404` for every row it refuses.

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
<sup><a href='/src/Scry.Server/ICommandPolicy.cs#L109-L114' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPayloadPolicyInterface' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/src/Scry.Tests/TestModel.cs#L1102-L1121' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandPayloadPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It returns `null` to allow the command, or a reason to refuse it. A refusal is a `403` carrying the reason, audited as a denial. The command is registered the same way as any other policy, and one policy type may implement this alongside `ICommandPolicy` or `ICommandReasons`. `options.AddCommandPayloadPolicy<TCommand, TPolicy>()` attaches a policy that implements only this.

It is the last check about the caller. The server that received the command runs the checks in this order:

1. The server's [read-only switch](#a-server-that-takes-no-commands), the same for every caller.
2. The caller-wide rule (`Allow` or `Refuse`), before the payload is read.
3. The payload is bound, and checked against its DataAnnotations.
4. The target is found and checked against its row rule.
5. The payload rule.
6. The command's [validators](#saying-what-was-wrong).
7. The command is accepted and dispatched.

So a payload rule only ever sees a target the caller may act on, and a refusal means nothing ran. That matters most on a [message bus](#over-a-message-bus), where the handler runs on a node that does not have the caller's identity: a permission that depends on the payload is decided here, not in the handler.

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

Errors come from three places.

**The command class's DataAnnotations.** Each rule the payload breaks is an error about the property the rule is on:

<!-- snippet: commandDataAnnotations -->
<a id='snippet-commandDataAnnotations'></a>
```cs
[Command(Result = typeof(ShiftCreated), Policy = typeof(CreateShiftPolicy))]
public class CreateShift
{
    [StringLength(40, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public Date Day { get; set; }
    public List<Perks> Perks { get; set; } = [];
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1049-L1059' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandDataAnnotations' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**Validators.** A rule the attributes cannot say, such as a day already full, goes in an `ICommandValidator<TCommand>`:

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L1065-L1096' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`errors.Add` names a member by expression, so a rename in the model is a compile error. It takes an index for an element of a list member, or no member for an error about the command as a whole. A host registers validators with `AddCommandValidator`, as many per command as it likes:

<!-- snippet: addCommandValidator -->
<a id='snippet-addCommandValidator'></a>
```cs
options => options.AddCommandValidator<CreateShift, CreateShiftValidator>()
```
<sup><a href='/src/Scry.Tests/CommandErrorTests.cs#L34-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-addCommandValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A validator is asked after the [payload policy](#deciding-from-the-payload), step 6 of that list, so it never tells a refused caller whether a name is taken. Every validator is asked, in the order registered, and the sender hears every error any of them found. It is resolved from the request's services where registered, and constructed otherwise. On a [message bus](#over-a-message-bus) it runs at the edge, before the command is dispatched.

DataAnnotations failures and validator errors both refuse the command before anything runs: a `400` with the code `InvalidPayload`, whose `error` says every error in one message and whose `errors` lists them.

**Handlers.** A handler that finds something wrong once it is running fails the command with the same errors, through `ScryCommandErrors<TCommand>` and `ThrowIfAny`:

<!-- snippet: handlerCommandErrors -->
<a id='snippet-handlerCommandErrors'></a>
```cs
var errors = new ScryCommandErrors<CreateShift>();
errors.Add(_ => _.Name, "That name is kept for the night roster.");
errors.Add("Shifts are booked through the rota this week.");
errors.ThrowIfAny();
```
<sup><a href='/src/Scry.Tests/CommandErrorTests.cs#L136-L141' title='Snippet source file'>snippet source</a> | <a href='#snippet-handlerCommandErrors' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ThrowIfAny` throws a `ScryCommandException` carrying the errors, whose message is the errors' own messages unless one is given. `new ScryCommandException(message, errors)` does the same directly. The command fails, and its receipt carries the errors beside `error`. A worker on a message bus cannot report errors: a handler that throws there is retried, and one that exhausts its retries fails with the fixed message.

### What the client sees

Both clients return a `Failed` outcome for an `InvalidPayload` refusal instead of throwing, as they do for a target that is gone. It is what a person typed, so it is an outcome to show. Every other refusal is something only a developer can act on, and still throws.

- In C#, `outcome.Errors` lists them, each naming its member by the generated class's property name, so `error.Member == nameof(CreateShift.Name)`. `outcome.Error` still says everything in one message.
- In [TypeScript](typescript.md), `outcome.errors` lists them, each naming its member by the key the payload is written with: `name`, not `Name`.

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L871-L878' title='Snippet source file'>snippet source</a> | <a href='#snippet-readOnlyPolicy' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/src/Scry.Tests/TestModel.cs#L881-L884' title='Snippet source file'>snippet source</a> | <a href='#snippet-whileReadOnly' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

While the policy returns a reason:

- **Every other command is refused with it**: a `409` with the code `ReadOnly`. It is asked before anything else, before the command's own policy and before the payload is read, so a caller is told nothing but what every caller is told. Nothing runs.
- **Capabilities report the reason.** The capabilities response lists each such command as refused with the reason, and carries the reason for the server as a whole as `readOnly`. Every row's `Can{Command}` reads `false` and its `WhyNot{Command}` the reason, whatever the command's own policy would have said.
- **Queries are answered as at any other time.** A command is the only way to write through Scry. The switch does not affect a [capability](capabilities.md). Its policy decides it as before.

Both clients return a `Failed` outcome carrying the reason for a `ReadOnly` refusal, as they do for a target that is gone: the switch was turned on after the screen enabled the button, which is a race the person lost. The client then reads what the caller may do again. `client.ReadOnly` in C#, and `commands.readOnly` in [TypeScript](typescript.md), say why for the server as a whole, for a banner, and are `null` while it takes commands. `CapabilitiesChanged` is raised when that reason changes.

The policy is asked once per call that needs it: once for a command sent, once for each capabilities request, and once for a query however many rows and capabilities it reads. It is synchronous, as every rule a query composes is. A host that keeps the switch in the database reads it through `context.Db`, once per call, or keeps it somewhere quicker to ask.

A few things follow from what it is:

- A command already accepted runs to its end. The switch decides what is accepted, not what is running.
- On a [message bus](#over-a-message-bus) the switch is asked at the edge, where the command arrives, as the other rules are.
- A [live query](live-queries.md) reading a capability hears of the switch at its next run. A host that turns it on or off through a command calls `Changes.NotifyAll()` on the processor, so every live query runs again.
- The policy may answer by who is asking, as any policy may, so a capability it decides is caller-dependent: a host answering conditionally (`QueryFreshness`) sets `CacheScope`, as for any command policy.


## Turning commands on

<!-- snippet: scryOptionsCommands -->
<a id='snippet-scryOptionsCommands'></a>
```cs
/// <summary>
/// How many commands may be in flight at once — accepted and not yet finished. Default zero, which
/// maps no command route at all: a server serves writes because it said it would, and one that has
/// not says nothing about the commands its model declares — every capability reads false.
/// </summary>
/// <remarks>
/// One past the limit is answered <c>503</c> with a <c>Retry-After</c>, and nothing about it runs.
/// When this is set, every command the model declares has to be handled — by a handler in the
/// container or a dispatcher that claims it — or the server refuses to start.
/// </remarks>
public int MaxPendingCommands { get; set; }

/// <summary>
/// How many of those one caller may have in flight, where <see cref="Caller"/> can say who is
/// asking. Default 20. One past it is answered <c>429</c>.
/// </summary>
public int MaxPendingCommandsPerCaller { get; set; } = 20;

/// <summary>
/// What a refusal reads as where the policy that refused gave no reason: a plain
/// <see cref="ICommandPolicy{TCommand}"/>, a command that is not available, or one a query reads
/// with no policy context to ask. It is the message of the 403 a plain policy's caller-wide
/// refusal answers with, too. Default "Not permitted.".
/// </summary>
/// <remarks>
/// Keeps <c>WhyNot{Command}</c> null exactly where <c>Can{Command}</c> is true, whichever kind of
/// policy decided. A policy that says why, <see cref="ICommandReasons{TCommand}"/>, is shown as it
/// says.
/// </remarks>
public string DefaultRefusal { get; set; } = "Not permitted.";

/// <summary>
/// How long a command is waited for before it is answered as pending. Default one second. A command
/// finishing inside it is answered with its outcome in one response; one that does not is answered
/// with a stream: pending at once, then the outcome when it lands.
/// </summary>
public TimeSpan CommandSyncWindow { get; set; } = TimeSpan.FromSeconds(1);

/// <summary>
/// How long a finished command's outcome is kept for a client asking for it again by its id.
/// Default five minutes. A command still pending after twelve times this is failed as having
/// received no completion — a handler that never answers must not hold its place for ever.
/// </summary>
public TimeSpan CommandRetention { get; set; } = TimeSpan.FromMinutes(5);

/// <summary>
/// The largest command body read, in bytes. Default 65,536 (64 KiB). One declaring more is refused
/// with a <c>413</c> before it is read, and one sending more is refused once it passes the limit.
/// </summary>
public int MaxCommandBytes { get; set; } = 64 * 1024;
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L249-L300' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Commands are off until the server sets how many it will have in flight at once. As with live queries, off means the routes are absent, not guarded: with `MaxPendingCommands` at zero no command route is mapped, every command's `Can*` reads `false`, and the host needs no handlers. The capabilities route stays mapped where the model declares a [capability](capabilities.md#commands-off). A host that turns commands on must route every command the model declares, to an in-process handler or to a dispatcher that claims it, or it refuses to start.

`MapScry` maps three routes alongside the query endpoints, under the same authorization as the endpoint:

| Route | Returns |
| --- | --- |
| `POST {pattern}/command` | The command's receipt as JSON if the command finished within `CommandSyncWindow`, otherwise a stream of receipts |
| `GET {pattern}/command/{id}` | The same response again, for the caller that sent the command. A client re-attaches with it. |
| `GET {pattern}/capabilities` | The commands this caller may send and the capabilities it has. Also mapped with commands off where the model declares a capability. |


## Seeing what a command wrote

The screen that sent a command sees what it wrote the same way every other screen does: through a live query.

<!-- snippet: commandsPageQuery -->
<a id='snippet-commandsPageQuery'></a>
```cs
protected override async Task OnInitializedAsync()
{
    // The Delete button of each row is its CanDeleteEmployee: the command's policy, decided per
    // row in the database, and decided again on every answer — so deactivating a row enables its
    // Delete as the next answer arrives.
    employees = Query
        .Employee
        .OrderBy(_ => _.Id)
        .Select(_ => new EmployeeRow(_.Id, _.Name, _.Active, _.CanDeleteEmployee))
        .Live()
        .Subscribe(
            answer =>
            {
                rows = answer;
                answered = true;
                InvokeAsync(StateHasChanged);
            },
            exception =>
            {
                error = exception.Message;
                InvokeAsync(StateHasChanged);
            });

    // What this caller may send at all, for the buttons bound to Query.Commands.Can*. False until
    // the server has said, and said again whenever a denial shows it has moved.
    Client.CapabilitiesChanged += Redraw;
    await Client.Ready;
    capable = true;
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L60-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The interceptor on the handler's context reports the handler's save. For a bulk write, the handler calls `ScryChanges.Notify`. The change probe or the poll catches anything else. A targeted command also reports its target as changed when it completes. That covers a handler that writes with `ExecuteUpdate` and a worker that reports nothing. If the interceptor reported the change as well, the two reports cause only one run.

The outcome and the live answer can arrive in either order. Over HTTP the outcome usually arrives first, and the table updates within `SubscriptionThrottle`. Over a bus, either can come first. So a screen should take its status from the outcome and its rows from the live query. A screen that must show its own write as soon as `Completed` arrives should run the query once more.


## A command that takes longer

The server waits up to `CommandSyncWindow` for a command's outcome. If the command finishes within that window, the server returns the outcome as JSON in one response. Otherwise it returns `200 text/event-stream`: a `result` event carrying the `Pending` receipt at once, then another carrying the outcome when it is ready, then the end of the stream. This is the same framing a live query uses, including heartbeats and a lifetime.

The client waits `CommandWait` (three seconds by default) before returning `Pending` and listing the command in `ScryClient.PendingWork`. The same stream later completes the outcome's `Completion`. If the stream is cut, or the server ends it to limit its lifetime, the client requests it again by the command's id, under the `ScryClient.Reconnect` policy. If that request does not find the command (it was pruned after `CommandRetention`, or the request went to a node that never had it), the outcome ends as `Unknown`. The same happens if the new request is refused, by a gateway's `401` or by a denial. The command was already accepted, so the refusal applies to the new request, not to the command, and only a receipt can say that the handler did not do the work.

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server
    participant Handler as Handler or worker

    App->>Client: SendCommandAsync(command)
    Client->>Server: POST {pattern}/command
    Note over Server: checks the command,<br/>accepts it, then dispatches it
    Server->>Handler: the command
    alt finished within CommandSyncWindow
        Handler-->>Server: outcome
        Server-->>Client: 200 with the receipt as JSON
        Client-->>App: Completed or Failed
    else still running
        Server-->>Client: 200 text/event-stream,<br/>a result event with the Pending receipt
        Note over Client: waits up to CommandWait<br/>for the outcome
        Client-->>App: Pending, listed in PendingWork
        opt the stream is cut or ends early
            Client->>Server: GET {pattern}/command/{id}
            Server-->>Client: the same stream again,<br/>or 404, and the outcome is Unknown
        end
        Handler-->>Server: outcome
        Server-->>Client: a result event with the outcome,<br/>then the end of the stream
        Client-->>App: Completion completes
    end
```

A Blazor app renders the pending-work panel once, next to the router:

<!-- snippet: pendingWorkMarkup -->
<a id='snippet-pendingWorkMarkup'></a>
```razor
<ScryPendingWork />
```
<sup><a href='/samples/Sample.WebClient/App.razor#L5-L7' title='Snippet source file'>snippet source</a> | <a href='#snippet-pendingWorkMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<img src="../samples/Sample.Tests/CommandUiTests.SamplePendingWork.verified.png" border="1" alt="The pending-work panel: one rename, pending for 3.2 seconds, with Clear finished and Close">

The panel opens when a command goes pending and shows each command until it ends. It removes a completed command after `CompletedLinger`. A failed or unknown command stays until it is cleared, because it reports something somebody should read. The store raises `Changed` on the synchronization context the command was sent from, so a WPF or Windows Forms list bound to it redraws without marshalling.

Each pending command holds one response open. Over HTTP/1.1, a browser opens at most six connections per origin, shared with live queries. HTTP/2 multiplexes them over one connection, and the hub carries them all on one socket.


## Over SignalR

A client created with `ScrySignalRClient.Create` sends commands over the hub, re-attaches over it when the connection comes back, and reads capabilities from it. The hub method calls the same processor, so the limits, policies and audit are the same, and the caller is identified the same way as by the HTTP endpoint. A refusal throws the same exception as over HTTP.

A write over a hub is not protected the way one over HTTP is. See [Security](#security).


## Over a message bus

A command does not have to be handled on the server. A dispatcher can claim it, carry it to a worker, and complete it when the worker reports how it ended. The client sees the same outcome, usually after the sync window has passed, and so through the streamed receipt.

With NServiceBus, the package that carries changes between servers also carries commands:

<!-- snippet: sampleNServiceBusCommands -->
<a id='snippet-sampleNServiceBusCommands'></a>
```cs
// RepriceOrder goes to the worker rather than to the in-process handler BackplaneHost
// registered: a dispatcher's claim comes first. The endpoint's routing says where it goes,
// and the worker's reply to this endpoint is what finishes it.
_.UseNServiceBusCommands(_ => _.For<RepriceOrder>());
```
<sup><a href='/samples/Sample.NServiceBusServer/NServiceBusServerHost.cs#L26-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: useNServiceBusCommands -->
<a id='snippet-useNServiceBusCommands'></a>
```cs
/// <summary>
/// On a Scry server: sends the commands it claims over NServiceBus, through the host's
/// <see cref="IMessageSession"/> and routed by the endpoint's own routing, and finishes each when
/// the worker that handled it replies. Claims every command the endpoint knows as an NServiceBus
/// <see cref="ICommand"/> by marker, and those <paramref name="configure"/> names — never the rest,
/// which stay with their in-process handlers.
/// </summary>
/// <remarks>
/// The endpoint has to be able to receive, since the reply comes back to it — and to this node, so
/// each node is an endpoint of its own, as the change backplane already needs.
/// </remarks>
public static ScryOptions UseNServiceBusCommands(this ScryOptions options, Action<BusCommands>? configure = null)
{
    var claims = new BusCommands();
    configure?.Invoke(claims);
    options.AddDispatcher(_ => new NServiceBusDispatcher(_, claims));
    return options;
}

/// <summary>
/// On an endpoint whose handlers handle commands a Scry server sends: replies to each with how it
/// ended, once its handlers are done and through the message's own context — so the reply leaves
/// only if the handlers' work is kept, and once for a message that was retried. A message that
/// exhausts recoverability is answered as failed as it goes to the error queue.
/// </summary>
/// <remarks>
/// Apart from <see cref="UseScryChanges"/>: a worker may reply without publishing changes, where the
/// servers hear of what it saved some other way. A command's own target is re-asked on completion
/// either way.
/// </remarks>
public static EndpointConfiguration UseScryCommands(this EndpointConfiguration configuration)
{
    var failed = new FailedCommands();
    configuration.GetSettings().Set(failed);
    configuration.EnableFeature<ScryCommandsFeature>();
    configuration.Pipeline.Register(
        new ScryCommandsBehavior(),
        "Replies to each command a Scry server sent with how it ended.");
    configuration.Recoverability().Failed(_ => _.OnMessageSentToErrorQueue(failed.Answer));
    return configuration;
}

/// <summary>
/// What a handler of a command with a result answers with, sent back to the server in the reply.
/// Serialized as the server's own results are, so it arrives as the client expects it.
/// </summary>
public static void SetScryResult(this IMessageHandlerContext context, object result)
{
    if (!context.Extensions.TryGet<CommandResult>(out var holder))
    {
        throw new InvalidOperationException(
            "SetScryResult was called while handling a message no Scry server sent as a command, or on an endpoint without UseScryCommands.");
    }

    holder.Json = JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options);
}

/// <summary>
/// The same, with the rows the result was made from: where the server's disclosure audit is on,
/// the receipt that carries the result is recorded as carrying them.
/// </summary>
public static void SetScryResult(this IMessageHandlerContext context, object result, params IEnumerable<ScryDisclosureRow> rows)
{
    context.SetScryResult(result);
    context.Extensions.Get<CommandResult>().Rows = ScryDisclosureRow.Serialize(rows);
}
```
<sup><a href='/src/Scry.Server.NServiceBus/ScryNServiceBusExtensions.cs#L56-L123' title='Snippet source file'>snippet source</a> | <a href='#snippet-useNServiceBusCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The worker's handler is an ordinary `IHandleMessages<T>`. The reply is sent through the message's own context, alongside the `ScryChanged` event. So it is sent only if the handler's work was kept (with the outbox, after the transaction commits), and only once for a retried message. When a message exhausts recoverability, its command is reported as failed as the message goes to the error queue.

MassTransit, Rebus and Wolverine each have their own package. Each claims no commands until configured to, carries no change backplane, and follows the same pattern: an option on the server, a completion handler on the server's bus, and a hook on the worker.

<!-- snippet: useMassTransitCommands -->
<a id='snippet-useMassTransitCommands'></a>
```cs
/// <summary>
/// On a Scry server: publishes the commands <paramref name="configure"/> names over MassTransit,
/// with their id and caller as headers, and finishes each when its consumer says how it ended.
/// Claims nothing until told, since nothing about a MassTransit message says it is one.
/// </summary>
/// <remarks>
/// The server's bus needs <see cref="AddScryCommandCompletions"/>, which is what hears the answers.
/// </remarks>
public static ScryOptions UseMassTransitCommands(this ScryOptions options, Action<BusCommands>? configure = null)
{
    var claims = new BusCommands();
    configure?.Invoke(claims);
    options.AddDispatcher(_ => new MassTransitDispatcher(_, claims));
    return options;
}

/// <summary>
/// On the server's bus: the consumers that hear how each command ended — the completion a worker
/// publishes when its consumer succeeds, and the fault MassTransit publishes once it has given up
/// on one. On temporary endpoints of their own, so that every node receives every answer — only
/// the node that dispatched a command holds it, and one queue shared between nodes would hand each
/// answer to one of them.
/// </summary>
/// <remarks>
/// A fault is how a failure is told, so a worker's bus must publish them, which it does unless
/// told not to. One that does not leaves a failed command to be failed by the server's own
/// retention, as "No completion was received", when <c>CommandRetention</c> has passed.
/// </remarks>
public static IBusRegistrationConfigurator AddScryCommandCompletions(this IBusRegistrationConfigurator configurator)
{
    configurator
        .AddConsumer<MassTransitCommandCompletedConsumer>()
        .Endpoint(_ => _.Temporary = true);
    configurator
        .AddConsumer<MassTransitCommandFaultConsumer>()
        .Endpoint(_ => _.Temporary = true);
    return configurator;
}

/// <summary>
/// On a worker's bus: publishes that each command a Scry server sent succeeded, once its consumers
/// are done. A failure is the fault MassTransit publishes once retries and redeliveries are spent,
/// so a retry that recovers from a failed attempt completes the command.
/// </summary>
public static void UseScryCommands(this IBusFactoryConfigurator configurator, IRegistrationContext context) =>
    configurator.UseConsumeFilter(typeof(ScryCommandFilter<>), context);

/// <summary>
/// What a consumer of a command with a result answers with, published back to the server with the
/// completion. Serialized as the server's own results are, so it arrives as the client expects it.
/// </summary>
public static void SetScryResult(this ConsumeContext context, object result)
{
    if (!context.TryGetPayload<CommandResult>(out var holder))
    {
        throw new InvalidOperationException(
            "SetScryResult was called while consuming a message no Scry server sent as a command, or on a bus without UseScryCommands.");
    }

    holder.Json = JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options);
}

/// <summary>
/// The same, with the rows the result was made from: where the server's disclosure audit is on,
/// the receipt that carries the result is recorded as carrying them.
/// </summary>
public static void SetScryResult(this ConsumeContext context, object result, params IEnumerable<ScryDisclosureRow> rows)
{
    context.SetScryResult(result);
    context.GetPayload<CommandResult>().Rows = ScryDisclosureRow.Serialize(rows);
}
```
<sup><a href='/src/Scry.Server.MassTransit/ScryMassTransitExtensions.cs#L6-L78' title='Snippet source file'>snippet source</a> | <a href='#snippet-useMassTransitCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: useRebusCommands -->
<a id='snippet-useRebusCommands'></a>
```cs
/// <summary>
/// On a Scry server: sends the commands <paramref name="configure"/> names over Rebus, with their id
/// and caller as headers and routed by the bus's own routing, and finishes each when the reply to
/// it arrives. Claims nothing until told, since nothing about a Rebus message says it is one.
/// </summary>
/// <remarks>
/// The server's bus needs <see cref="RebusCommandCompletedHandler"/> registered as a handler, and
/// an input queue of its own on each node, since that is where the reply comes back to.
/// </remarks>
public static ScryOptions UseRebusCommands(this ScryOptions options, Action<BusCommands>? configure = null)
{
    var claims = new BusCommands();
    configure?.Invoke(claims);
    options.AddDispatcher(_ => new RebusDispatcher(_, claims));
    return options;
}

/// <summary>
/// On a worker's bus: replies to each message a Scry server sent as a command with how it ended —
/// once its handlers have returned, inside the message's own transaction, so the reply leaves only
/// if their work is kept. A message that exhausts its delivery attempts is answered as failed as it
/// goes to the error queue.
/// </summary>
public static OptionsConfigurer EnableScryCompletion(this OptionsConfigurer options)
{
    options.Register(_ => new CompletionSender(_.Get<ISerializer>(), _.Get<ITransport>(), _.Get<IMessageTypeNameConvention>()));
    options.Decorate<IPipeline>(
        _ => new PipelineStepInjector(_.Get<IPipeline>())
            .OnReceive(new CompletionStep(_.Get<CompletionSender>()), PipelineRelativePosition.After, typeof(DispatchIncomingMessageStep)));
    options.Decorate<IErrorHandler>(_ => new CompletionErrorHandler(_.Get<IErrorHandler>(), _.Get<CompletionSender>()));
    return options;
}

/// <summary>
/// What a handler of a command with a result answers with, sent back to the server in the reply.
/// Serialized as the server's own results are, so it arrives as the client expects it.
/// </summary>
public static void SetScryResult(this IMessageContext context, object result)
{
    if (!context.Headers.ContainsKey(ScryCommandHeaders.CommandId))
    {
        throw new InvalidOperationException("SetScryResult was called while handling a message no Scry server sent as a command.");
    }

    var step = context.IncomingStepContext;
    var holder = step.Load<CommandResult>();
    if (holder is null)
    {
        holder = new();
        step.Save(holder);
    }

    holder.Json = JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options);
}

/// <summary>
/// The same, with the rows the result was made from: where the server's disclosure audit is on,
/// the receipt that carries the result is recorded as carrying them.
/// </summary>
public static void SetScryResult(this IMessageContext context, object result, params IEnumerable<ScryDisclosureRow> rows)
{
    context.SetScryResult(result);
    context.IncomingStepContext.Load<CommandResult>().Rows = ScryDisclosureRow.Serialize(rows);
}
```
<sup><a href='/src/Scry.Server.Rebus/ScryRebusExtensions.cs#L6-L71' title='Snippet source file'>snippet source</a> | <a href='#snippet-useRebusCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: useWolverineCommands -->
<a id='snippet-useWolverineCommands'></a>
```cs
/// <summary>
/// On a Scry server: sends the commands <paramref name="configure"/> names over Wolverine, with
/// their id and caller as headers and routed by the application's own routing, and finishes each
/// when the response to it arrives. Claims nothing until told, since nothing about a Wolverine
/// message says it is one.
/// </summary>
/// <remarks>
/// The server's Wolverine options need <see cref="AddScryCommandCompletions"/>, which is what hears
/// the responses.
/// </remarks>
public static ScryOptions UseWolverineCommands(this ScryOptions options, Action<BusCommands>? configure = null)
{
    var claims = new BusCommands();
    configure?.Invoke(claims);
    options.AddDispatcher(_ => new WolverineDispatcher(_, claims));
    return options;
}

extension(WolverineOptions options)
{
    /// <summary>On the server's Wolverine options: the handler that hears how each command ended.</summary>
    public WolverineOptions AddScryCommandCompletions()
    {
        options.Discovery.IncludeType(typeof(WolverineCommandCompletedHandler));
        return options;
    }

    /// <summary>
    /// On a worker's Wolverine options: responds to each message a Scry server sent as a command with
    /// how it ended, once its handler has returned. For a message that ends in the error queue, add
    /// <see cref="AndScryFailure"/> to the error policy that sends it there.
    /// </summary>
    public WolverineOptions UseScryCommands()
    {
        options.Policies.AddMiddleware(typeof(ScryCommandMiddleware), _ => _.MessageType != typeof(WolverineCommandCompleted));
        return options;
    }
}

/// <summary>
/// On a worker's error policy, after <c>MoveToErrorQueue</c>: also answers the command whose
/// message it is as failed, to the server waiting for it — which would otherwise hold it pending
/// until it gave up on it.
/// </summary>
public static IAdditionalActions AndScryFailure(this IAdditionalActions actions) =>
    actions.And(ScryCommandMiddleware.Failed, "Answers the Scry command whose message this is as failed.");

/// <summary>
/// What a handler of a command with a result answers with, sent back to the server in the
/// response. Serialized as the server's own results are, so it arrives as the client expects it.
/// </summary>
public static void SetScryResult(this IMessageContext context, object result) =>
    ScryCommandMiddleware.SetResult(Envelope(context), JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options));

/// <summary>
/// The same, with the rows the result was made from: where the server's disclosure audit is on,
/// the receipt that carries the result is recorded as carrying them.
/// </summary>
public static void SetScryResult(this IMessageContext context, object result, params IEnumerable<ScryDisclosureRow> rows) =>
    ScryCommandMiddleware.SetResult(
        Envelope(context),
        JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options),
        ScryDisclosureRow.Serialize(rows));
```
<sup><a href='/src/Scry.Server.Wolverine/ScryWolverineExtensions.cs#L6-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-useWolverineCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

With one of these packages, a worker's writes reach live queries through the target notification on completion, a change probe, or the poll.


## Hosting without HTTP

`ScryProcessor.SendCommand` is the programmatic form of the command endpoint, for a host's own transport. It enforces every bound (validation, policies, the target check, the limits) and yields the receipts. It throws for each refusal before anything is dispatched. `Receipt` is the programmatic re-attach, and `Capabilities` reads the capabilities. On the client, the `ScryClient` constructor takes `commandTransport`, `receiptTransport` and `capabilitiesTransport` alongside the query delegates. Without them, sending a command throws a `NotSupportedException` that says which transport to supply, and `Can` returns `false`.


## Security

- The payload is bound into the server's own class, through only the properties the server allows. Unknown members are rejected, enums are accepted by name only, and nesting depth is limited. The command name the client sends is looked up among the server's commands, and the client's class is never trusted.
- A target the caller may not act on gets exactly the same response as one that does not exist. The exception is a row the caller can read whose `ICommandReasons` policy refuses it. That row's `WhyNot*` member already shows the reason, so the `409` carrying it tells the caller nothing new. A reason shows a value of the row only as part of a joined reason, and the server reads that value the way a query reads it: allow-listed, masked and audited. See [Showing the row's own values](#showing-the-rows-own-values).
- When the [disclosure audit](disclosure-audit.md) is on, each receipt sent to a caller is recorded with the row the command was sent against, and so is the list of commands a caller may send. A handler whose result contains data from other rows names those rows, with `context.Discloses` in process or `SetScryResult(result, rows)` on a bus. The receipt carrying the result is then recorded as carrying them. See [What host code sends](disclosure-audit.md#what-host-code-sends).
- A command's outcome is returned again only to the caller that sent it. Anyone else who requests it by its id gets the same response as for an unknown command.
- The read-only switch is asked before anything about the caller or the command, so its refusal tells every caller the same thing.
- An error names only a member the sender set, or none. One naming anything else fails the command with the fixed message. A validator is asked only once the caller is allowed to send the payload, so it cannot be used to learn whether a name is taken.
- Capabilities are advisory. They decide what a screen enables, never what the server accepts.
- Commands are off by default, and when they are off no command route is mapped. Only the capabilities route stays, and only where the model declares a capability.
- Over HTTP, a command needs a JSON content type, which a cross-site form cannot declare. A write over a SignalR hub has no such content type, and a WebSocket handshake is not subject to CORS. So a hub that authenticates by cookie must keep that cookie at `SameSite=Lax` or `Strict`, or check the handshake's `Origin`.
- A hub call has no HTTP request of its own. So a policy that needs the caller reads it from a scoped service that a hub filter fills, not from `IHttpContextAccessor`.

See [Security](security.md#commands) for the full security model.


## What it does not do

- No transaction spans two commands, and nothing orders commands carried over a bus.
- The client neither retries a refused command nor queues one while offline. The caller decides what to do about a refusal.
- Re-attaching works only on the same node. The node that accepted a command keeps its outcome, so a client that asks a different node is told the command is unknown. Pin a client to its node, or accept `Unknown` outcomes across a deployment.


## From F#

<!-- snippet: fsharpCommand -->
<a id='snippet-fsharpCommand'></a>
```fs
/// A command from F#: the generated class, its properties set in the constructor call, sent through
/// the generated facade. The outcome is a Task like any other — Completed where the server decided
/// it within its sync window, Pending with its Completion to await where it did not.
let rename (query: ScryQuery) (id: int) (name: string) =
    query.Commands.RenameEmployee(RenameEmployee(Id = id, Name = name))

/// A command that answers with a result: the typed outcome's Value is the class the handler
/// answered with, read only once EnsureCompleted has said the command did complete.
let hire (query: ScryQuery) (name: string) (departmentId: int) =
    task {
        let! outcome =
            query.Commands.CreateEmployee(CreateEmployee(Name = name, DepartmentId = departmentId, Status = Status.FullTime))

        return outcome.EnsureCompleted().Value.Id
    }
```
<sup><a href='/samples/Sample.FSharp/Commands.fs#L8-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-fsharpCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->
