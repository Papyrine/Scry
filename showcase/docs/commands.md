# Commands

How the desk changes anything: a claim lodged, a reserve set, a payment approved, the books frozen for month end.

Nothing in Brindle is written by a query. Every change is a command, a small class in the model that says what is wanted, and the server decides whether this caller may have it, against this row, with these values, at this moment. What it decides is also what the app draws: a button is on because the server said the command would be taken, and off with the server's own sentence as its reason.

[Messaging](messaging.md) covers the three commands that take longer than a request and are done by a worker.


## What a command is

A class in `Brindle.Model/Commands`, marked `[Command]`. Its properties are what a form fills in, and the generator gives every client a method to send it:

<!-- snippet: brindleLodgeClaim -->
<a id='snippet-brindleLodgeClaim'></a>
```cs
[Command(Result = typeof(ClaimLodged))]
public class LodgeClaim
{
    [StringLength(16, MinimumLength = 1)]
    public string PolicyNumber { get; set; } = "";

    /// <summary>Where it happened, which is the desk that will work it.</summary>
    public int RegionId { get; set; }

    public LossType LossType { get; set; }

    public DateOnly LossDate { get; set; }

    [StringLength(200, MinimumLength = 10)]
    public string Summary { get; set; } = "";

    /// <summary>What was lost or damaged, a line each.</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>What each line is claimed at, in the order of <see cref="Items"/>.</summary>
    public List<decimal> Amounts { get; set; } = [];

    /// <summary>
    /// How it reached Brindle. Added in the second contract, and optional for that reason: a client
    /// of the first sends no such property, and its claim is lodged as taken by phone.
    /// </summary>
    public Channel? Channel { get; set; }
}

public class ClaimLodged
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
}
```
<sup><a href='/showcase/Brindle.Model/Commands/ClaimCommands.cs#L7-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLodgeClaim' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Most commands are about one row, and say which kind:

<!-- snippet: brindleApprovePayment -->
<a id='snippet-brindleApprovePayment'></a>
```cs
[Command(typeof(Payment))]
public class ApprovePayment
{
    public int Id { get; set; }
}
```
<sup><a href='/showcase/Brindle.Model/Commands/PaymentCommands.cs#L22-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleApprovePayment' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Naming the target does three things. The server finds the row through the same row policies a query goes through, so a command about a claim its caller cannot read is answered as a claim that is not there. The row can be asked whether the command would be taken (`CanApprovePayment`, a member of every payment). And a command that completes tells every live query that read the row.

Thirteen commands in all:

| Command | About | Who may send it | Where it runs |
| --- | --- | --- | --- |
| `LodgeClaim` | | The desk in its own region, or a customer on a policy of their own | In the request |
| `AssignClaim` | A claim | A supervisor or operations | In the request |
| `AddNote` | A claim | Staff; legal advice only by a supervisor or the fraud team | In the request, and during the freeze |
| `SetReserve` | A claim | The desk, up to its own authority | In the request |
| `ProposePayment` | A claim | The desk | In the request |
| `ApprovePayment` | A payment | The desk, up to its own authority | In the request |
| `WithdrawClaim` | A claim | The desk, or the customer whose claim it is | In the request |
| `ReopenClaim` | A claim | A supervisor | In the request, past the archive's filter |
| `IssuePayment` | A payment | Finance | The worker |
| `ScreenClaim` | A claim | A fraud analyst | The worker |
| `ReassignClaims` | | A supervisor or operations | The worker |
| `StartFreeze` | | Finance | In the request |
| `EndFreeze` | | Finance | In the request, and during the freeze |


## What the server asks, in order

A host says which policies, validators and handlers its commands have. The model names none of them: a policy is the server's, and the model is the contract a client is generated from.

<!-- snippet: brindleCommandOptions -->
<a id='snippet-brindleCommandOptions'></a>
```cs
public static void UseBrindleCommands(this ScryOptions options, IConfiguration configuration)
{
    // Commands are off until a server says how many it will have in flight. A desk of a few
    // hundred people does not have two hundred writes running at one moment; past it, a caller
    // is told to come back, and nothing about the command runs.
    options.MaxPendingCommands = 200;
    options.MaxPendingCommandsPerCaller = 10;

    // How long the server waits for the worker before it answers that a command is pending.
    options.CommandSyncWindow = configuration.GetValue("Brindle:CommandSyncWindow", TimeSpan.FromSeconds(1));

    // Who may send each command, against which rows, and why not. The model names none of
    // these: a policy is the server's, and the model is the contract.
    options.AddCommandPolicy<LodgeClaim, LodgeClaimPolicy>();
    options.AddCommandPolicy<AssignClaim, AssignClaimPolicy>();
    options.AddCommandPolicy<AddNote, AddNotePolicy>();
    options.AddCommandPolicy<RecordChannel, RecordChannelPolicy>();
    options.AddCommandPolicy<SetReserve, SetReservePolicy>();
    options.AddCommandPolicy<WithdrawClaim, WithdrawClaimPolicy>();
    options.AddCommandPolicy<ReopenClaim, ReopenClaimPolicy>();
    options.AddCommandPolicy<ProposePayment, ProposePaymentPolicy>();
    options.AddCommandPolicy<ApprovePayment, ApprovePaymentPolicy>();
    options.AddCommandPolicy<IssuePayment, IssuePaymentPolicy>();
    options.AddCommandPolicy<ScreenClaim, ScreenClaimPolicy>();
    options.AddCommandPolicy<MoveCaseload, ReassignClaimsPolicy>();
    options.AddCommandPolicy<StartFreeze, FreezePolicy>();
    options.AddCommandPolicy<EndFreeze, FreezePolicy>();

    // What a form got wrong, field by field. Asked after every policy, so somebody refused is
    // told nothing about the data.
    options.AddFluentValidator<LodgeClaim, LodgeClaimValidator>();
    options.AddFluentValidator<AssignClaim, AssignClaimValidator>();
    options.AddFluentValidator<ProposePayment, ProposePaymentValidator>();
    options.AddFluentValidator<MoveCaseload, ReassignClaimsValidator>();

    // What a desk anyone can reach will not have written on it. Each of these asks PublicText,
    // which takes everything unless Brindle:Public is set.
    options.AddFluentValidator<AddNote, AddNoteValidator>();
    options.AddFluentValidator<WithdrawClaim, WithdrawClaimValidator>();
    options.AddFluentValidator<StartFreeze, StartFreezeValidator>();

    // The month-end freeze: one switch, asked before anything else about a command.
    options.UseReadOnlyPolicy<FreezePolicy>();

    // A command is kept whole or not at all.
    options.UseCommandTransaction<ClaimsTransaction>();

    // The three that take longer than a request should go to the worker, over Wolverine. Every
    // check above still runs here first: the worker is handed only what was allowed.
    options.UseWolverineCommands(_ => _
        .For<IssuePayment>()
        .For<ScreenClaim>()
        .For<MoveCaseload>());

    // What became of each of those is kept for whoever sent it, so that they are told wherever
    // they next are: another tab, another node, after a restart.
    if (BrindleMessaging.InMemory(configuration))
    {
        options.UseCommandMailbox(configure: Mailbox);
    }
    else
    {
        // The migrator made the table. A node that could make it could also drop it.
        options.UseSqlServerCommandMailbox(
            BrindleMessaging.Connection(configuration),
            _ => _.CreateTables = false,
            Mailbox);
    }
}

// Scry lets one caller read their mailbox from ten places at once, which is generous for a
// person. Brindle's callers are eight personas that everyone trying it signs in as, so one of
// them is many people, each with a window or three.
static void Mailbox(ScryCommandMailboxOptions mailbox) =>
    mailbox.MaxReadersPerCaller = 200;
```
<sup><a href='/showcase/Brindle.Server/Commands/BrindleCommands.cs#L52-L128' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCommandOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A command goes through these in a fixed order, and stops at the first that refuses:

1. **Is the desk frozen?** Asked first, of every command not marked `WhileReadOnly`.
1. **May this caller send it at all?** `Refuse(context)`, before the payload is read.
1. **Does the payload bind?** Types, and the model's `[StringLength]` and `[Range]`.
1. **Is its row there for this caller, and does the row allow it?** One query: the source's row policies, the key, and the policy's `RefuseRow`.
1. **Do these values pass, for this caller?** The payload policy, which may read the database.
1. **Is the form right?** The validators, every one, into one list of errors.
1. The handler runs.

```mermaid
flowchart TD
    freeze{{"Is the desk frozen,<br/>and does that stop it?"}}
    freeze -- Yes --> frozen["409, with<br/>the freeze's reason"]
    freeze -- No --> caller{{"May this caller<br/>send it at all?"}}
    caller -- No --> forbidden["403"]
    caller -- Yes --> bind{{"Does the payload bind?"}}
    bind -- No --> unbound["400"]
    bind -- Yes --> row{{"Is its row there, and<br/>does the row allow it?"}}
    row -- "Not there" --> gone["404"]
    row -- "There, and refused" --> refused["409, with<br/>the row's reason"]
    row -- "Yes, or it has no row" --> values{{"Do these values pass,<br/>for this caller?"}}
    values -- No --> denied["403"]
    values -- Yes --> form{{"Is the form right?"}}
    form -- No --> invalid["400, with<br/>every error found"]
    form -- Yes --> accepted{{"Accepted. Is it one<br/>the worker does?"}}
    accepted -- No --> handler["Its handler runs,<br/>in the request"]
    accepted -- Yes --> queue["Put on the<br/>work queue"]
```

The worker does three of Brindle's commands, and [Messaging](messaging.md) follows one from there. Scry makes a few checks of its own around these, such as how many commands may be in flight, and [Command policies](/docs/command-policies.md) has them all in order.

Each refusal has a status of its own, and the client turns each into something a page can show:

| Refused by | Status | What the client gets |
| --- | --- | --- |
| The freeze | 409 | A failed outcome with the freeze's reason, and its capabilities read again |
| The caller-wide policy, or the payload policy | 403 | `ScryPermissionException` |
| Binding: not the types the command declares | 400 | `ScryRequestException`, since the mistake is the client's and not the form's |
| DataAnnotations, a validator | 400 | A failed outcome whose `Errors` name each member, and the line of a list |
| A row that is absent, hidden or not this caller's | 404 | A failed outcome: the row is gone |
| A row the caller reads and the policy refuses | 409 | A failed outcome with the row's reason |


## Who may, and why not

A policy that only says no is of little use to a form. Brindle's implement `ICommandReasons`, which answers with a sentence, and the sentence is the button's tooltip.

A supervisor gives claims out, and a closed claim has nobody to be given to:

<!-- snippet: brindleAssignPolicy -->
<a id='snippet-brindleAssignPolicy'></a>
```cs
sealed class AssignClaimPolicy :
    ICommandReasons<AssignClaim, Claim>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.Is(StaffRole.Supervisor) ||
            caller.Is(StaffRole.OpsAdmin))
        {
            return null;
        }

        return "Claims are given out by a supervisor.";
    }

    // Decided in the database, row by row, as the member a list reads to draw its button. A row this
    // answers null for may be assigned; any other is told why not, here and when the command is sent.
    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim is not given to anyone."
            : null;
}
```
<sup><a href='/showcase/Brindle.Server/Commands/ClaimCommandPolicies.cs#L64-L87' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAssignPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`RefuseRow` is an expression, not a method that runs. Scry writes it into the SQL of any query that asks a claim for `CanAssignClaim` or `WhyNotAssignClaim`, so a list of fifty claims is told which of them can be assigned in the statement that read them. The same expression is the check when the command arrives.

A reason may show values, of the caller and of the row:

<!-- snippet: brindleReservePolicy -->
<a id='snippet-brindleReservePolicy'></a>
```cs
sealed class SetReservePolicy :
    ICommandReasons<SetReserve, Claim>,
    ICommandPayloadPolicy<SetReserve>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().WorksClaims() ? null : "Reserves are set by the claims desk.";

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim holds no reserve."
            : null;

    public ValueTask<string?> Refuse(SetReserve command, ScryPolicyContext context, Cancel cancel)
    {
        var limit = context.Caller().AuthorityLimit;
        if (command.Amount > limit)
        {
            return new($"{Says.Money(command.Amount)} is over your authority of {Says.Money(limit)}. A supervisor can set it.");
        }

        return new((string?)null);
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/ClaimCommandPolicies.cs#L113-L137' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReservePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleApprovePolicy -->
<a id='snippet-brindleApprovePolicy'></a>
```cs
sealed class ApprovePaymentPolicy :
    ICommandReasons<ApprovePayment, Payment>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().WorksClaims() ? null : "Payments are approved by the claims desk.";

    public Expression<Func<Payment, string?>> RefuseRow(ScryPolicyContext context)
    {
        // Worked out before the expression is written, so each is a value the row cannot have set.
        var limit = context.Caller().AuthorityLimit;
        var over = $"It is over your authority of {Says.Money(limit)}.";
        return _ => _.Status != PaymentStatus.Proposed
            ? "It is no longer waiting for approval."
            : _.Amount > limit
                ? over
                : null;
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/PaymentCommandPolicies.cs#L22-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleApprovePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An adjuster with authority to £5,000 who opens the kitchen fire sees its £15,650 payment with Approve switched off, and under it the reason. A supervisor sees the button on. Neither page decided that:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimPhoto.verified.png" border="1" alt="The kitchen fire as an adjuster, with the Lens on. In the payments list the Approve button is off, and under it the reason: the payment is over the authority of five thousand pounds its reader has.">

`CommandTests.WhoMaySendWhat` is the reviewed record of which desk is offered which command:

<!-- snippet: brindleWhoMaySend -->
<a id='snippet-brindleWhoMaySend'></a>
```cs
[Test]
public async Task WhoMaySendWhat()
{
    // The reviewed record: a line for each persona and each command, as their screen is told it.
    // Null is allowed; anything else is the reason a button is off.
    var app = await commands.Value;
    var record = new Dictionary<string, object>();
    foreach (var login in everyone)
    {
        var desk = await app.As(login);
        await desk.Scry.Ready;
        var may = desk.Query.Commands;
        record[login] = new
        {
            LodgeClaim = may.WhyNotLodgeClaim,
            AssignClaim = may.WhyNotAssignClaim,
            AddNote = may.WhyNotAddNote,
            SetReserve = may.WhyNotSetReserve,
            WithdrawClaim = may.WhyNotWithdrawClaim,
            ReopenClaim = may.WhyNotReopenClaim,
            ProposePayment = may.WhyNotProposePayment,
            ApprovePayment = may.WhyNotApprovePayment,
            IssuePayment = may.WhyNotIssuePayment,
            ScreenClaim = may.WhyNotScreenClaim,
            ReassignClaims = may.WhyNotReassignClaims,
            StartFreeze = may.WhyNotStartFreeze,
            EndFreeze = may.WhyNotEndFreeze
        };
    }

    await Verify(record).AddScrubber(_ => _.Replace("null", "allowed"));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CommandTests.cs#L167-L200' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWhoMaySend' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleAuthorityTest -->
<a id='snippet-brindleAuthorityTest'></a>
```cs
[Test]
public async Task APaymentIsApprovedWithinTheApproversAuthority()
{
    var app = await commands.Value;
    var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));

    // £15,650, waiting. An adjuster's authority is £5,000. The row says so before anything is
    // sent: the same rule, read as a member of the row, in the database.
    var adjuster = await app.As("priya");
    var row = await Scry.Linq.ScryQueryableExtensions.SingleAsync(
        adjuster.Query.Payment
            .Where(_ => _.Id == payment)
            .Select(_ => new {_.CanApprovePayment, _.WhyNotApprovePayment}));
    await Assert.That(row!.CanApprovePayment).IsFalse();
    await Assert.That(row.WhyNotApprovePayment).IsEqualTo("It is over your authority of £5,000.");

    // Sent anyway, as a client that ignored the button would. The server decides it again, and
    // says the same thing.
    var refused = await adjuster.Query.Commands.ApprovePayment(new() {Id = payment});
    await Assert.That(refused.Status).IsEqualTo(ScryCommandStatus.Failed);
    await Assert.That(refused.Error).IsEqualTo("It is over your authority of £5,000.");

    // A supervisor's reaches it.
    var supervisor = await app.As("marcus");
    var approved = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
    await Assert.That(approved.Status).IsEqualTo(ScryCommandStatus.Completed);

    await using var data = app.NewContext();
    var stored = await data.Payments.Include(_ => _.Claim).SingleAsync(_ => _.Id == payment);
    await Assert.That(stored.Status).IsEqualTo(PaymentStatus.Approved);
    await Assert.That(stored.ApprovedById).IsEqualTo(supervisor.Session.Id);
    await Assert.That(stored.Claim!.Status).IsEqualTo(ClaimStatus.Approved);

    // And once approved it cannot be approved again, by anyone.
    var again = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
    await Assert.That(again.Error).IsEqualTo("It is no longer waiting for approval.");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CommandTests.cs#L202-L240' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAuthorityTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## What a form got wrong

The lodge form has a policy number, a region, a date, a sentence and a list of lines. The model's attributes bound the lengths. Everything else is a validator, which reads the database and answers with every problem at once, each against the property it is about. Brindle's validators are [FluentValidation](https://docs.fluentvalidation.net) rules, run by Scry through `Scry.Server.FluentValidation`: a rule for a member, a rule for each line of a list, and where several fields hang on one read of the database, a custom rule that names the field each failure is about:

<!-- snippet: brindleLodgeValidator -->
<a id='snippet-brindleLodgeValidator'></a>
```cs
sealed class LodgeClaimValidator :
    AbstractValidator<LodgeClaim>
{
    const int MostLines = 20;
    const int LongestLine = 100;

    public LodgeClaimValidator(DeskClock clock, PublicText text)
    {
        // The policy is read once and says one thing, against whichever field it is about.
        RuleFor(_ => _)
            .CustomAsync(
                async (command, context, cancel) =>
                {
                    var number = command.PolicyNumber;
                    var policy = await context.Scry().Db.Set<Policy>()
                        .Where(_ => _.Number == number)
                        .Select(_ => new {_.StartsOn, _.EndsOn, _.Status})
                        .FirstOrDefaultAsync(cancel);

                    if (policy is null)
                    {
                        context.AddFailure(nameof(LodgeClaim.PolicyNumber), $"No policy is numbered '{number}'.");
                    }
                    else if (policy.Status == PolicyStatus.Cancelled)
                    {
                        context.AddFailure(nameof(LodgeClaim.PolicyNumber), "That policy was cancelled.");
                    }
                    else if (command.LossDate < policy.StartsOn ||
                             command.LossDate > policy.EndsOn)
                    {
                        context.AddFailure(
                            nameof(LodgeClaim.LossDate),
                            $"The policy covered {policy.StartsOn:d MMM yyyy} to {policy.EndsOn:d MMM yyyy}.");
                    }
                });

        RuleFor(_ => _.LossDate)
            .Must(_ => _ <= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .WithMessage("The loss cannot be in the future.");

        RuleFor(_ => _.RegionId)
            .MustAsync((_, id, context, cancel) => context.Scry().Db.Set<Region>().AnyAsync(region => region.Id == id, cancel))
            .WithMessage("Choose the region it happened in.");

        RuleFor(_ => _.Items)
            .NotEmpty()
            .WithMessage("List at least one thing lost or damaged.");

        // The lines are a list of text, which an attribute on the command can hold to neither a
        // count nor a length. A claim lodged by staff has its lines written into one note.
        RuleFor(_ => _.Items)
            .Must(_ => _.Count <= MostLines)
            .WithMessage($"List no more than {MostLines} things. Put the rest in a note.");
        RuleForEach(_ => _.Items)
            .MaximumLength(LongestLine)
            .WithMessage($"Say what this is in {LongestLine} characters or fewer.");

        // What a desk anyone can reach will not have written on it, each against its own field.
        RuleFor(_ => _.Summary).Presentable(text);
        RuleForEach(_ => _.Items).Presentable(text);

        // About the form as a whole: no one field is wrong.
        RuleFor(_ => _)
            .Must(_ => _.Items.Count == _.Amounts.Count)
            .WithMessage("Every line needs a description and an amount.");

        // One error per line that is wrong, naming the line.
        When(
            _ => _.Items.Count == _.Amounts.Count,
            () =>
            {
                RuleForEach(_ => _.Items)
                    .NotEmpty()
                    .WithMessage("Say what this is.");

                RuleForEach(_ => _.Amounts)
                    .GreaterThan(0)
                    .WithMessage("An amount is more than nothing.");
            });
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/Validators.cs#L10-L92' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLodgeValidator' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An error in a list carries the index of its line. The page puts each where it belongs:

<img src="../Brindle.IntegrationTests/Browser/CommandJourneyTests.AClaimIsLodgedOnceEveryLineOfTheFormIsRight.verified.png" border="1" alt="The lodge form with two errors: under the policy number, no policy is numbered POL-NOPE, and under the second line's empty item, say what this is">

<!-- snippet: brindleLodgePage -->
<a id='snippet-brindleLodgePage'></a>
```cs
async Task Lodge()
{
    if (lodging)
    {
        return;
    }

    // Sent as typed. Nothing is checked here first: the server is the one place the rules are,
    // and it answers with every problem at once, each against its field.
    var command = new LodgeClaim
    {
        PolicyNumber = policy.Trim(),
        RegionId = region,
        LossType = loss,
        LossDate = lossDate,
        Summary = summary.Trim(),
        Items = [.. lines.Select(_ => _.Item)],
        Amounts = [.. lines.Select(_ => _.Amount ?? 0)],

        // This form is the desk's, and the desk takes claims by phone.
        Channel = Channel.Phone
    };

    lodging = true;
    try
    {
        ScryCommandOutcome<ClaimLodged>? lodged = null;
        if (await sending.Send("lodge", async () => lodged = await Query.Commands.LodgeClaim(command)) is null ||
            lodged is null)
        {
            return;
        }

        // Slow, it is listed under Work, and the form stays as it was sent until the answer
        // comes. The answer is dealt with the same either way.
        var ended = await lodged.Completion;
        if (sending.Ended(ended) &&
            !disposed)
        {
            // The handler's answer: the claim it opened, to go straight to.
            Navigation.NavigateTo(Session.Link($"claims/{ended.Value.Id}"));
        }
    }
    finally
    {
        lodging = false;
        answered = true;
    }
}
```
<sup><a href='/showcase/Brindle.Web/Pages/LodgePage.razor.cs#L61-L111' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLodgePage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

DataAnnotations are checked before any validator runs, so a summary that is too short is reported alone; the validators' errors arrive together once the attributes pass.

<!-- snippet: brindleValidationTest -->
<a id='snippet-brindleValidationTest'></a>
```cs
[Test]
public async Task AFormIsToldEverythingWrongWithItAtOnce()
{
    var app = await commands.Value;
    var desk = await app.As("priya");

    var outcome = await desk.Query.Commands.LodgeClaim(
        new()
        {
            PolicyNumber = "POL-NOPE",
            RegionId = desk.Session.RegionId!.Value,
            LossType = LossType.Theft,
            LossDate = new(2026, 7, 1),
            Summary = "Bicycle taken from the shed overnight",
            Items = ["Bicycle", " "],
            Amounts = [650m, 0m]
        });

    // Not thrown: what a person typed is an outcome to show. Nothing ran, and every problem is
    // here, each naming the property of the command it is about and, in a list, which line.
    await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
    await Verify(outcome.Errors.Select(_ => new {_.Member, _.Index, _.Message}));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CommandTests.cs#L62-L86' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleValidationTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A validator runs after every policy. Somebody who may not lodge a claim is told so, and learns nothing about which policy numbers exist.


## Handlers

An in-request handler runs on the request's own services and context, inside the request, and its answer is the response:

<!-- snippet: brindleLodgeHandler -->
<a id='snippet-brindleLodgeHandler'></a>
```cs
sealed class LodgeClaimHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<LodgeClaim, ClaimLodged>
{
    public async Task<ClaimLodged> Handle(LodgeClaim command, ScryCommandContext context, Cancel cancel)
    {
        var now = clock.GetUtcNow();
        var policy = await data.Policies.SingleAsync(_ => _.Number == command.PolicyNumber, cancel);
        var who = caller.Value;

        var claim = new Claim
        {
            PolicyId = policy.Id,
            RegionId = command.RegionId,

            // Whoever took the call keeps it, where that is an adjuster.
            AdjusterId = who.Is(StaffRole.Adjuster) ? who.Id : null,
            Status = ClaimStatus.Lodged,
            LossType = command.LossType,
            LossDate = command.LossDate,
            LodgedAt = now,

            // A client of the first contract sends none, and the desk took every claim by phone then.
            Channel = command.Channel ?? Channel.Phone,
            DueAt = Promise.For(ClaimStatus.Lodged, now),
            Summary = command.Summary,
            ClaimedAmount = command.Amounts.Sum(),

            // Not yet numbered: the number is made from the key, which the database gives.
            Number = $"NEW-{context.CommandId:N}"[..16]
        };
        data.Claims.Add(claim);

        // Saved here, to learn the key. The host runs each command in a transaction, so this save
        // and the one after it are kept together or not at all.
        await data.SaveChangesAsync(cancel);
        claim.Number = $"BR-{now.Year}-{claim.Id:000000}";

        if (who.IsStaff)
        {
            var lines = command.Items.Zip(command.Amounts, (item, amount) => $"{item.Trim()} ({Says.Money(amount)})");
            data.ClaimNotes.Add(
                new()
                {
                    ClaimId = claim.Id,
                    AuthorId = who.Id,
                    WrittenAt = now,
                    Text = $"Lodged by phone. Claimed: {string.Join("; ", lines)}."
                });
        }

        await data.SaveChangesAsync(cancel);
        return new()
        {
            Id = claim.Id,
            Number = claim.Number
        };
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/ClaimHandlers.cs#L31-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLodgeHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleNoteHandler -->
<a id='snippet-brindleNoteHandler'></a>
```cs
sealed class AddNoteHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<AddNote>
{
    // No save: the pipeline saves the request's context once this returns, and the save is what
    // tells every live query reading the claim's notes to run again.
    public Task Handle(AddNote command, ScryCommandContext context, Cancel cancel)
    {
        data.ClaimNotes.Add(
            new()
            {
                ClaimId = command.ClaimId,
                AuthorId = caller.Value.Id,
                WrittenAt = clock.GetUtcNow(),
                Text = command.Text.Trim(),
                Privileged = command.Privileged
            });
        return Task.CompletedTask;
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/ClaimHandlers.cs#L119-L139' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleNoteHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A handler for a command about a row has little left to check, since the row was found and the rule applied before it ran:

<!-- snippet: brindleApproveHandler -->
<a id='snippet-brindleApproveHandler'></a>
```cs
sealed class ApprovePaymentHandler(ClaimsContext data, CurrentCaller caller) :
    ICommandHandler<ApprovePayment>
{
    public async Task Handle(ApprovePayment command, ScryCommandContext context, Cancel cancel)
    {
        // The row was found through the caller's row policies and passed the command's own rule,
        // in one query, before this ran. So it is there, it is theirs to read, it is waiting for
        // approval and it is within their authority: nothing here checks any of that again.
        var payment = await data.Payments.SingleAsync(_ => _.Id == command.Id, cancel);
        payment.Status = PaymentStatus.Approved;
        payment.ApprovedById = caller.Value.Id;

        var claim = await data.Claims.SingleAsync(_ => _.Id == payment.ClaimId, cancel);
        if (claim.Status == ClaimStatus.Assessing)
        {
            claim.Status = ClaimStatus.Approved;
        }
    }
}
```
<sup><a href='/showcase/Brindle.Server/Commands/ClaimHandlers.cs#L221-L241' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleApproveHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### One transaction

Each command runs inside one transaction on the request's context, begun before the first check and committed after the handler returns:

<!-- snippet: brindleCommandTransaction -->
<a id='snippet-brindleCommandTransaction'></a>
```cs
sealed class ClaimsTransaction(ClaimsContext data) :
    ICommandTransaction
{
    IDbContextTransaction? transaction;

    public async Task Begin(Cancel cancel) =>
        transaction = await data.Database.BeginTransactionAsync(cancel);

    public Task Commit(Cancel cancel) =>
        transaction!.CommitAsync(cancel);

    // Disposed without a commit, it undoes what was begun: a refused command, a handler that threw,
    // a caller who left.
    public ValueTask DisposeAsync() =>
        transaction?.DisposeAsync() ?? ValueTask.CompletedTask;
}
```
<sup><a href='/showcase/Brindle.Server/Commands/BrindleCommands.cs#L5-L22' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCommandTransaction' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

So the row a policy checked is the row the handler changed, and a handler that saves twice and then throws leaves nothing behind:

<!-- snippet: brindleTransactionTest -->
<a id='snippet-brindleTransactionTest'></a>
```cs
[Test]
public async Task ACommandThatFailsHalfWayLeavesNothingBehind()
{
    await using var app = await BrindleApp.Start("Transaction");
    var desk = await app.As("priya");
    var policy = Seeded.PolicyOf(app, Stories.Roof(app));

    // Lodging saves twice: the claim, to learn its key, then the number made from that key.
    // Here the number the next claim would be given is already taken, so the second save fails.
    await using (var data = app.NewContext())
    {
        var last = await data.Claims.IgnoreQueryFilters().MaxAsync(_ => _.Id);
        await data.Claims
            .Where(_ => _.Id == last)
            .ExecuteUpdateAsync(_ => _.SetProperty(claim => claim.Number, $"BR-2026-{last + 1:000000}"));
    }

    var outcome = await desk.Query.Commands.LodgeClaim(
        new()
        {
            PolicyNumber = policy,
            RegionId = desk.Session.RegionId!.Value,
            LossType = LossType.Storm,
            LossDate = new(2026, 5, 29),
            Summary = "Fence panels down along the back garden",
            Items = ["Fence panels"],
            Amounts = [380m]
        });

    // The caller is told it failed and nothing of why: that is in the server's log.
    await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);

    // And the claim the first save wrote is not there. The host runs every command inside one
    // transaction, so a command is kept whole or not at all.
    await using var after = app.NewContext();
    var kept = await after.Claims
        .IgnoreQueryFilters()
        .CountAsync(_ => _.Summary == "Fence panels down along the back garden");
    await Assert.That(kept).IsEqualTo(0);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/FreezeTests.cs#L62-L103' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTransactionTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Past the archive

An archived claim is hidden from every query by the model's filter. Reopening one has to find it all the same, and says so in the model:

<!-- snippet: brindleReopenClaim -->
<a id='snippet-brindleReopenClaim'></a>
```cs
[Command(typeof(Claim), IgnoreQueryFilters = true)]
public class ReopenClaim
{
    public int Id { get; set; }
}
```
<sup><a href='/showcase/Brindle.Model/Commands/ClaimCommands.cs#L94-L100' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReopenClaim' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The row policies still apply: `IgnoreQueryFilters` lifts the model's filter and nothing of Scry's.

<!-- snippet: brindleReopenTest -->
<a id='snippet-brindleReopenTest'></a>
```cs
[Test]
public async Task ASupervisorReopensAClaimTheArchiveHides()
{
    var app = await commands.Value;
    var desk = await app.As("marcus");
    var archived = Stories.Archived(app);

    // No query that does not ask past the filter can see it. The command finds it all the same:
    // it is marked to, and the host lets that one filter be lifted.
    var before = await Scry.Linq.ScryQueryableExtensions.CountAsync(desk.Query.Claim.Where(_ => _.Id == archived));
    await Assert.That(before).IsEqualTo(0);

    var outcome = await desk.Query.Commands.ReopenClaim(new() {Id = archived});
    await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);

    var after = await Scry.Linq.ScryQueryableExtensions.SingleAsync(
        desk.Query.Claim.Where(_ => _.Id == archived).Select(_ => new {_.Status, _.Archived}));
    await Assert.That(after!.Status).IsEqualTo(Scry.Generated.ClaimStatus.Assessing);
    await Assert.That(after.Archived).IsFalse();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CommandTests.cs#L321-L342' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReopenTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The month-end freeze

While finance closes the books, nothing that moves money or a claim's standing is taken. That is one policy, asked before anything else about a command:

<!-- snippet: brindleFreezePolicy -->
<a id='snippet-brindleFreezePolicy'></a>
```cs
sealed class FreezePolicy(FreezeState state) :
    IReadOnlyPolicy,
    ICommandReasons<StartFreeze>,
    ICommandReasons<EndFreeze>
{
    public string? ReadOnly(ScryPolicyContext context) =>
        state.Reason(context.Db) is { } reason
            ? $"The desk is frozen for month end: {reason}"
            : null;

    // Who may start it, and who may end it: finance, both.
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().Is(StaffRole.Finance) ? null : "The month-end freeze is finance's to start and end.";
}
```
<sup><a href='/showcase/Brindle.Server/Commands/Freeze.cs#L143-L158' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFreezePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Two commands are marked to go through it. A note, because the desk goes on answering the phone:

<!-- snippet: brindleAddNote -->
<a id='snippet-brindleAddNote'></a>
```cs
[Command(typeof(Claim), WhileReadOnly = true)]
public class AddNote
{
    public int ClaimId { get; set; }

    [StringLength(2000, MinimumLength = 1)]
    public string Text { get; set; } = "";

    /// <summary>Legal advice, which only some of the desk may read, and so only they may write.</summary>
    public bool Privileged { get; set; }
}
```
<sup><a href='/showcase/Brindle.Model/Commands/ClaimCommands.cs#L56-L68' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAddNote' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And the command that ends the freeze, which the freeze must not stop:

<!-- snippet: brindleEndFreeze -->
<a id='snippet-brindleEndFreeze'></a>
```cs
[Command(WhileReadOnly = true)]
public class EndFreeze;
```
<sup><a href='/showcase/Brindle.Model/Commands/FreezeCommands.cs#L15-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleEndFreeze' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Whether the desk is frozen is a row, so every node agrees; a node keeps what it read for a second, since the question is asked on every command and on every query that reads what a caller may do.

While it is on, every capability answers no with the freeze's reason, and `ScryClient.ReadOnly` carries that reason for the banner across the top of every page:

<img src="../Brindle.IntegrationTests/Browser/CommandJourneyTests.TheDeskIsFrozenAndEveryButtonSaysSo.verified.png" border="1" alt="The kitchen fire during the freeze: a banner says the desk is frozen for month end, every action button is off, and a note added during the freeze is at the top of the notes">

A page cannot tell, during the freeze, which commands its caller would otherwise be offered: the server answers every one the same way. So the staff app shows every button, off, with the reason, in place of guessing.

<!-- snippet: brindleFreezeTest -->
<a id='snippet-brindleFreezeTest'></a>
```cs
[Test]
public async Task WhileTheDeskIsFrozenOnlyNotesAreTaken()
{
    await using var app = await BrindleApp.Start("Freeze");
    var claim = Stories.Roof(app);
    var finance = await app.As("felix");
    var desk = await app.As("priya");
    const string frozen = "The desk is frozen for month end: May's books are closing.";

    // Only finance starts it, which a client knows once it has read what its caller may do.
    await desk.Scry.Ready;
    await Assert.That(desk.Query.Commands.WhyNotStartFreeze).IsEqualTo("The month-end freeze is finance's to start and end.");
    var started = await finance.Query.Commands.StartFreeze(new() {Reason = "May's books are closing."});
    await Assert.That(started.Status).IsEqualTo(ScryCommandStatus.Completed);

    // A write is refused, with the reason, as an outcome to show and not an exception.
    var refused = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_500m});
    await Assert.That(refused.Status).IsEqualTo(ScryCommandStatus.Failed);
    await Assert.That(refused.Error).IsEqualTo(frozen);

    // The client read what it may do again on being refused: one place for a banner to read,
    // and every command's own reason says the same.
    await desk.Scry.RefreshCapabilitiesAsync();
    await Assert.That(desk.Scry.ReadOnly).IsEqualTo(frozen);
    await Assert.That(desk.Query.Commands.WhyNotSetReserve).IsEqualTo(frozen);

    // So does the row, which is what turns a button off.
    var row = await Scry.Linq.ScryQueryableExtensions.SingleAsync(
        desk.Query.Claim
            .Where(_ => _.Id == claim)
            .Select(_ => new {_.CanSetReserve, _.WhyNotSetReserve, _.CanAddNote}));
    await Assert.That(row!.CanSetReserve).IsFalse();
    await Assert.That(row.WhyNotSetReserve).IsEqualTo(frozen);

    // A note is marked WhileReadOnly, so the file can still be written on.
    await Assert.That(row.CanAddNote).IsTrue();
    var note = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang; told them of the freeze."});
    await Assert.That(note.Status).IsEqualTo(ScryCommandStatus.Completed);

    // Nobody else ends it, and ending it is itself allowed while frozen.
    var supervisor = await app.As("marcus");
    await Assert.ThrowsAsync<ScryPermissionException>(() => supervisor.Query.Commands.EndFreeze(new()));
    var ended = await finance.Query.Commands.EndFreeze(new());
    await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

    var taken = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_500m});
    await Assert.That(taken.Status).IsEqualTo(ScryCommandStatus.Completed);
    await desk.Scry.RefreshCapabilitiesAsync();
    await Assert.That(desk.Scry.ReadOnly).IsNull();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/FreezeTests.cs#L9-L60' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFreezeTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleFreezePage -->
<a id='snippet-brindleFreezePage'></a>
```cs
async Task StartFreeze()
{
    if (await freezing.Send("freeze", () => Query.Commands.StartFreeze(new() {Reason = reason.Trim()})) is not null)
    {
        // What every caller may do has just changed. This client asks again, and everything
        // bound to it, here and in the layout, is drawn again when the answer arrives.
        await Client.RefreshCapabilitiesAsync();
    }

    sent = true;
}

async Task EndFreeze()
{
    if (await freezing.Send("thaw", () => Query.Commands.EndFreeze(new())) is not null)
    {
        reason = "";
        await Client.RefreshCapabilitiesAsync();
    }

    sent = true;
}
```
<sup><a href='/showcase/Brindle.Web/Pages/DeskPage.razor.cs#L59-L82' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFreezePage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## In the staff app

A claim's page asks what its caller may do with the claim in the same batch that reads the claim:

<!-- snippet: brindleClaimActions -->
<a id='snippet-brindleClaimActions'></a>
```cs
public static IQueryable<ClaimActions> ActionsOn(this ScryQuery query, int id) =>
    query
        .Claim
        .Where(_ => _.Id == id)
        .Select(_ => new ClaimActions(
            _.CanAssignClaim,
            _.WhyNotAssignClaim,
            _.CanAddNote,
            _.WhyNotAddNote,
            _.CanSetReserve,
            _.WhyNotSetReserve,
            _.CanProposePayment,
            _.WhyNotProposePayment,
            _.CanWithdrawClaim,
            _.WhyNotWithdrawClaim,
            _.CanReopenClaim,
            _.WhyNotReopenClaim,
            _.CanScreenClaim,
            _.WhyNotScreenClaim));
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L161-L181' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimActions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every send goes through one small class, which holds what a form needs to draw: whether something is in flight, the errors by member and line, and the sentence to show when the server said no.

<!-- snippet: brindleSending -->
<a id='snippet-brindleSending'></a>
```cs
public async Task<ScryCommandOutcome?> Send(string name, Func<Task<ScryCommandOutcome>> send, string? pending = null)
{
    Clear();
    Busy = name;
    try
    {
        var outcome = await send();
        switch (outcome.Status)
        {
            case ScryCommandStatus.Completed:
                return outcome;

            // Accepted, which is every check passed, and handed to the worker. The app carries
            // on: the command is listed under Work until it ends.
            case ScryCommandStatus.Pending:
                Note = pending ?? "Sent. It is listed under Work until it is done.";
                return outcome;

            // Refused or failed, as an outcome and not an exception.
            default:
                Refused(outcome);
                return null;
        }
    }
    catch (ScryPermissionException exception)
    {
        // A refusal for who is asking, or for what they asked for. Its words are written for
        // the person, by the policy that refused.
        Error = exception.Message;
        return null;
    }
    catch (ScryRequestException exception)
    {
        Error = exception.Message;
        return null;
    }
    finally
    {
        Busy = null;
    }
}

/// <summary>
/// What became of a command answered as pending: whether it was done. Where it was not, the
/// reason is kept to be shown just as it would have been had it come at once, which is what a
/// refusal from a slow server is owed.
/// </summary>
public bool Ended(ScryCommandOutcome outcome)
{
    Clear();
    if (outcome.Status == ScryCommandStatus.Completed)
    {
        return true;
    }

    Refused(outcome);
    return false;
}

// The reason a policy gave, or what a validator found wrong with each field.
void Refused(ScryCommandOutcome outcome)
{
    Errors = outcome.Errors;
    Error = Errors.Any(_ => _.Member is not null) ? null : outcome.Error ?? "It could not be done.";
}
```
<sup><a href='/showcase/Brindle.Web/Commands/Sending.cs#L54-L120' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSending' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A page sends a command and reads its part of the page again when the command has finished:

<!-- snippet: brindleSendFromPage -->
<a id='snippet-brindleSendFromPage'></a>
```cs
// Every button and form on the page ends here, whichever panel it is in. Done: the form closes
// and the page reads itself again, so everything on it is what the server now says. Accepted
// and under way: the same, once the work ends. Refused: the reason is shown where the person
// is looking.
async Task Do(ClaimCommand command)
{
    if (sending.Busy is not null)
    {
        return;
    }

    var claim = Id;
    var typed = draft with {};
    waiting = null;
    writing = true;
    try
    {
        if (await sending.Send(command.Name, command.Send, command.Pending) is not { } outcome)
        {
            return;
        }

        draft.Form = null;
        draft.Note = "";
        draft.Privileged = false;
        if (outcome.Status == ScryCommandStatus.Pending)
        {
            waiting = typed;
            _ = Follow(outcome, typed, claim);
            return;
        }

        await Read();
    }
    finally
    {
        writing = false;

        answered = true;

        // The button that opened the form, or what is left of the payment's row.
        next = [$"[data-testid='do-{command.Name}']", "[data-testid='payment-actions'] button", "[data-testid='payments'] h2"];
    }
}

async Task Follow(ScryCommandOutcome outcome, Draft typed, int claim)
{
    var ended = await outcome.Completion;
    if (disposed ||
        claim != Id)
    {
        return;
    }

    // Shown as it would have been at once, unless the person has gone on to something else: that
    // is left alone, and Work says how this ended. By reference, since two buttons pressed one
    // after the other hold the same nothing.
    if (ReferenceEquals(waiting, typed))
    {
        waiting = null;
        if (!sending.Ended(ended))
        {
            PutBack(typed);
            answered = true;
        }
    }

    // Still this claim's page: read it again, with what the worker did.
    await Read();
    await InvokeAsync(StateHasChanged);
}

// A server slower than the client waits says no after the form has closed. It opens again as it
// was sent, for what was wrong to be shown in it. A note begun since is kept.
void PutBack(Draft typed)
{
    if (draft.Note.Length > 0)
    {
        typed.Note = draft.Note;
        typed.Privileged = draft.Privileged;
    }

    draft = typed;
}
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L341-L426' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSendFromPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A refusal lands under the field it is about:

<img src="../Brindle.IntegrationTests/Browser/CommandJourneyTests.APaymentPastTheReserveIsRefusedAtItsField.verified.png" border="1" alt="The kitchen fire as a supervisor with the propose payment form open: under the amount of nine thousand, the server's sentence that it takes payments past the reserve of sixteen thousand">

A page keeps its button waiting for three seconds, and then carries on as it does for work that was handed to the worker: the form closes, and the command is listed under Work. A server that is only slow can still say no after that. The refusal belongs at the field all the same, so the form opens again as it was sent, with what was wrong, and the keyboard's focus goes to the field as it would have at once, unless the person has moved it since the form closed. Where the person has opened another form or sent something else by then, that is left alone, and Work says how the first one ended. A note begun in the meantime is kept. A client that waits no time at all makes every answer a late one, which is how the page is tested for it:

<!-- snippet: brindleLateAnswerTest -->
<a id='snippet-brindleLateAnswerTest'></a>
```cs
[Test]
public async Task ARefusalThatComesLateOpensTheFormAgainAsItWasSent()
{
    var app = await writing.Value;
    await using var context = await PageHost.SignedIn("marcus", app: app);
    WaitForNothing(context);
    var page = await Open(context, Stories.Kitchen(app));

    await page.Find("[data-testid='do-propose']").ClickAsync(new());
    page.Find("[data-testid='propose-amount']").Change("9000");
    page.Find("[data-testid='propose-payee']").Change("Marlow & Sons");
    await page.Find("[data-testid='form-propose']").SubmitAsync();

    // The person writes a note while they wait. On the page's dispatcher, since the answer may
    // draw the page again while bUnit is finding the field.
    await page.InvokeAsync(() => page.Find("[data-testid='note-text']").Change("Rang Mr Marlow about the kitchen."));
    await page.WaitForStateAsync(() => page.FindAll("[data-testid='error-amount']").Count == 1, patience);

    await Assert.That(page.Find("[data-testid='form-propose'] [data-testid='error-amount']").TextContent).Contains("past the reserve");
    await Assert.That(page.Find("[data-testid='propose-amount']").GetAttribute("value")).IsEqualTo("9000");
    await Assert.That(page.Find("[data-testid='propose-payee']").GetAttribute("value")).IsEqualTo("Marlow & Sons");

    // It no longer says that it was sent and is being worked on, and the note is as it was.
    await Assert.That(page.FindAll("[data-testid='action-note']")).IsEmpty();
    await Assert.That(page.Find("[data-testid='note-text']").GetAttribute("value")).IsEqualTo("Rang Mr Marlow about the kitchen.");
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/CommandPageTests.cs#L204-L231' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLateAnswerTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The lodge form stays as it was sent until its answer comes, with its button off, since a second press would open a second claim.

Three levels of test cover a button, and each asserts what only it can see:

<!-- snippet: brindleButtonTest -->
<a id='snippet-brindleButtonTest'></a>
```cs
// After the test that finds the same payment waiting: this one approves it.
[Test]
[DependsOn(nameof(AButtonThatIsOffIsReachedByTheKeyboardSaysWhyAndSendsNothing))]
public async Task AButtonIsOffWithTheServersReasonAndOnForSomeoneWithTheAuthority()
{
    var app = await writing.Value;
    var kitchen = Stories.Kitchen(app);

    // £15,650 is waiting on the kitchen fire. To an adjuster the button is there, off, and
    // says why: all of it read from the payment's row, with the page.
    await using var adjuster = await PageHost.SignedIn("priya", app: app);
    var hers = await Open(adjuster, kitchen);
    await Assert.That(PageHost.Off(hers.Find("[data-testid='do-approve']"))).IsTrue();
    await Assert.That(hers.Find("[data-testid='why-not-approve']").TextContent).IsEqualTo("It is over your authority of £5,000.");

    // To a supervisor it is on. Pressed, it is one command, and the page reads itself again.
    await using var supervisor = await PageHost.SignedIn("marcus", app: app);
    var traffic = supervisor.Services.GetRequiredService<Traffic>();
    var his = await Open(supervisor, kitchen);

    // The page holds a query open on the claim, and its first answer is on its way. Pressed
    // before it lands, the button's own write overtakes it: the page is then told what the
    // file was, finds that is not what it shows, and reads once more than this test counts.
    var live = supervisor.Services.GetRequiredService<Brindle.Web.Live.LiveDesk>();
    for (var attempt = 0; attempt < 400 && live.State != Brindle.Web.Live.LiveState.Live; attempt++)
    {
        await Task.Delay(25);
    }

    var approve = his.Find("[data-testid='do-approve']");
    await Assert.That(PageHost.Off(approve)).IsFalse();

    await approve.ClickAsync(new());
    await his.WaitForStateAsync(() => his.FindAll("[data-testid='do-approve']").Count == 0, patience);

    await Assert.That(his.Find("[data-testid='payments'] .pill").TextContent).IsEqualTo("Approved");

    // The page, the command, a word to the server that its outcome was seen here (so that the
    // mailbox need not offer it to this person's other windows), and the page again.
    await Assert.That(traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(
        [
            ApiHost.QueryRoute,
            $"{ApiHost.QueryRoute}/batch",
            $"{ApiHost.QueryRoute}/command",
            $"{ApiHost.QueryRoute}/command/mailbox/ack",
            ApiHost.QueryRoute,
            $"{ApiHost.QueryRoute}/batch"
        ]);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/CommandPageTests.cs#L11-L61' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleButtonTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleLodgePageTest -->
<a id='snippet-brindleLodgePageTest'></a>
```cs
[Test]
public async Task TheLodgeFormIsToldWhatIsWrongAtEachFieldAndEachLine()
{
    var app = await writing.Value;
    await using var context = await PageHost.SignedIn("priya", app: app);
    var page = context.Render<LodgePage>();
    await page.WaitForStateAsync(() => page.FindAll("[data-testid='lodge-region'] option").Count > 0, patience);

    page.Find("[data-testid='lodge-policy']").Change("POL-NOPE");
    page.Find("[data-testid='lodge-summary']").Change("Shed broken into and tools taken");
    await page.Find("[data-testid='lodge-add-line']").ClickAsync(new());
    page.FindAll("[data-testid='line-item']")[0].Change("Cordless drill");
    page.FindAll("[data-testid='line-amount']")[0].Change("180");
    page.FindAll("[data-testid='line-amount']")[1].Change("95");
    await page.Find("[data-testid='lodge']").SubmitAsync();
    await page.WaitForStateAsync(() => page.FindAll(".field-error").Count > 0, patience);

    // Two problems, found by the server in one go, each put where it belongs: one against the
    // policy number, the other against the second line's item.
    await Assert.That(page.Find("[data-testid='error-policy']").TextContent).IsEqualTo("No policy is numbered 'POL-NOPE'.");
    var lines = page.FindAll("[data-testid='lodge-line']");
    await Assert.That(lines[0].QuerySelectorAll(".field-error").Length).IsEqualTo(0);
    await Assert.That(lines[1].QuerySelector("[data-testid='error-line-item']")!.TextContent).IsEqualTo("Say what this is.");

    // Put right, the claim is opened, and the page goes to it.
    page.Find("[data-testid='lodge-policy']").Change(Seeded.PolicyOf(app, Stories.Roof(app)));
    page.FindAll("[data-testid='line-item']")[1].Change("Lawnmower");
    await page.Find("[data-testid='lodge']").SubmitAsync();
    var navigation = context.Services.GetRequiredService<NavigationManager>();
    await page.WaitForStateAsync(() => navigation.Uri.Contains("/claims/", StringComparison.Ordinal), patience);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/CommandPageTests.cs#L170-L202' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLodgePageTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleRefusedInTheBrowser -->
<a id='snippet-brindleRefusedInTheBrowser'></a>
```cs
[Test]
public async Task APaymentPastTheReserveIsRefusedAtItsField()
{
    // The kitchen fire has £16,000 set aside and £15,650 of it already proposed, so another
    // £9,000 is more than the reserve covers.
    ExpectARefusedCommand();
    var page = await SignedIn("marcus");
    await OpenClaim(page, "Kitchen fire from chip pan");
    await page.Locator("[data-testid='do-propose']").ClickAsync();
    await page.Locator("[data-testid='propose-amount']").FillAsync("9000");
    await page.Locator("[data-testid='propose-payee']").FillAsync("Edwin Marlow");
    await page.Locator("[data-testid='submit-propose']").ClickAsync();

    // The server's sentence, under the field it is about. Nothing was written.
    await Assertions.Expect(page.Locator("[data-testid='form-propose'] [data-testid='error-amount']"))
        .ToContainTextAsync("past the reserve");
    await Assertions.Expect(page.Locator("[data-testid='payments'] tbody tr")).ToHaveCountAsync(1);

    // And the person is put in that field, to put it right.
    await Assertions.Expect(page.Locator("[data-testid='propose-amount']")).ToBeFocusedAsync();

    await ClearWork(page);
    await Verify(await Capture(page, whole: true), "png");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/CommandJourneyTests.cs#L17-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRefusedInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A browser logs any response of 400 or above as an error, and the browser tests fail on a console error. A test that expects a refused command says so first (`ExpectARefusedCommand`), and everything else the page logs is still held against it.


## What a command costs

A command is one `POST` to `/api/query/command`, whichever command it is. A page then reads what changed: the claim's page sends its batch again. Where the server keeps a mailbox, the client also acknowledges each outcome it showed (`POST /api/query/command/mailbox/ack`), so that the server does not offer it to the caller's other windows. `CommandPageTests` asserts what an approval costs: the page, the command, the acknowledgement, the page again.

With the Lens on, the action bar is a part of the page like any other, and the list of everything asked names each command sent.
