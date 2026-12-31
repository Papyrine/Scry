using Microsoft.EntityFrameworkCore;
using ClaimStatus = Brindle.Model.ClaimStatus;
using PaymentStatus = Brindle.Model.PaymentStatus;

/// <summary>
/// Writes. Each is a command the staff app sends, sent here the same way: through the generated
/// facade, to the same server, as a persona. Everything a test writes goes into a database of this
/// class's own, since every other class reads the seed as it was made.
/// </summary>
public class CommandTests
{
    static readonly Lazy<Task<BrindleApp>> commands = new(async () => Stories.Remember(await BrindleApp.Start("Commands")));

    static readonly string[] everyone = ["priya", "marcus", "dana", "felix", "olive", "sam", "tomas", "harriet"];

    // begin-snippet: brindleLodgeTest
    [Test]
    public async Task AnAdjusterLodgesAClaimAndIsToldItsNumber()
    {
        var app = await commands.Value;
        var desk = await app.As("priya");
        var policy = Seeded.PolicyOf(app, Stories.Roof(app));

        var outcome = await desk.Query.Commands.LodgeClaim(
            new()
            {
                PolicyNumber = policy,
                RegionId = desk.Session.RegionId!.Value,
                LossType = LossType.Water,
                LossDate = new(2026, 5, 30),
                Summary = "Washing machine hose split and flooded the kitchen",
                Items = ["Kitchen flooring", "Washing machine"],
                Amounts = [1_850m, 420m]
            });

        // Handled in the request that sent it, so the first answer is the outcome, with the result
        // the handler returned.
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(outcome.Value.Number).IsEqualTo($"BR-2026-{outcome.Value.Id:000000}");

        await using var data = app.NewContext();
        var claim = await data.Claims
            .Include(_ => _.Notes)
            .SingleAsync(_ => _.Id == outcome.Value.Id);
        await Verify(
                new
                {
                    claim.Status,
                    claim.LossType,
                    claim.LossDate,
                    claim.LodgedAt,
                    claim.DueAt,
                    claim.ClaimedAmount,
                    claim.Reserve,
                    Adjuster = claim.AdjusterId == desk.Session.Id,
                    Notes = claim.Notes.Select(_ => _.Text)
                })
            .DontScrubDateTimes();
    }
    // end-snippet

    // begin-snippet: brindleValidationTest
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
    // end-snippet

    [Test]
    public async Task AFormsLinesAreHeldToACountAndALength()
    {
        // A list of text has no attribute for either, and staff's lines are written into one note:
        // without these the only limit on that note was the size of a whole command.
        var app = await commands.Value;
        var desk = await app.As("priya");

        var outcome = await desk.Query.Commands.LodgeClaim(
            new()
            {
                PolicyNumber = "POL-NOPE",
                RegionId = desk.Session.RegionId!.Value,
                LossType = LossType.Theft,
                LossDate = new(2026, 5, 30),
                Summary = "Everything taken from the shed overnight",
                Items = [.. Enumerable.Range(0, 21).Select(_ => _ == 3 ? new string('x', 101) : new string('x', 100))],
                Amounts = [.. Enumerable.Repeat(10m, 21)]
            });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(
                outcome.Errors
                    .Where(_ => _.Member == nameof(LodgeClaim.Items))
                    .Select(_ => $"{_.Index}: {_.Message}"))
            .IsEquivalentTo(
            [
                ": List no more than 20 things. Put the rest in a note.",
                "3: Say what this is in 100 characters or fewer."
            ]);
    }

    [Test]
    public async Task AFormsAttributesAreCheckedBeforeItsValidator()
    {
        // The summary's length is an attribute on the command. Broken, it is refused before the
        // validator has read anything from the database.
        var app = await commands.Value;
        var desk = await app.As("priya");

        var outcome = await desk.Query.Commands.LodgeClaim(
            new()
            {
                PolicyNumber = "POL-NOPE",
                RegionId = desk.Session.RegionId!.Value,
                LossDate = new(2026, 5, 30),
                Summary = "Short",
                Items = [],
                Amounts = []
            });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(outcome.Errors.Single().Member).IsEqualTo(nameof(LodgeClaim.Summary));
    }

    [Test]
    public async Task AnAdjusterLodgesOnlyInTheirOwnRegion()
    {
        var app = await commands.Value;
        var desk = await app.As("priya");
        var elsewhere = Seeded.RegionOtherThan(app, desk.Session.RegionId!.Value);

        // A rule about what the command carries, so it is asked once the payload has been read, and
        // refused as a permission: a 403, which a client throws.
        var refused = await Assert.ThrowsAsync<ScryPermissionException>(
            () => desk.Query.Commands.LodgeClaim(
                new()
                {
                    PolicyNumber = Seeded.PolicyOf(app, Stories.Roof(app)),
                    RegionId = elsewhere,
                    LossDate = new(2026, 5, 30),
                    Summary = "Fence panels down across the back garden",
                    Items = ["Fence"],
                    Amounts = [900m]
                }));

        await Assert.That(refused!.Message).IsEqualTo("An adjuster lodges claims in their own region, which for you is North.");
    }

    // begin-snippet: brindleWhoMaySend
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
    // end-snippet

    // begin-snippet: brindleAuthorityTest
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
    // end-snippet

    [Test]
    public async Task AReserveIsSetWithinTheSettersAuthority()
    {
        var app = await commands.Value;
        var desk = await app.As("priya");
        var claim = Stories.Roof(app);

        var refused = await Assert.ThrowsAsync<ScryPermissionException>(
            () => desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 7_500m}));
        await Assert.That(refused!.Message).IsEqualTo("£7,500 is over your authority of £5,000. A supervisor can set it.");

        var set = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_600m});
        await Assert.That(set.Status).IsEqualTo(ScryCommandStatus.Completed);

        await using var data = app.NewContext();
        await Assert.That(await data.Claims.Where(_ => _.Id == claim).Select(_ => _.Reserve).SingleAsync()).IsEqualTo(4_600m);
    }

    [Test]
    public async Task ACommandAgainstARowTheCallerCannotReadFindsNothing()
    {
        // The burglary is in the South. To an adjuster in the North it is not there, as a query and
        // as the target of a command, and the answer says no more than that.
        var app = await commands.Value;
        var desk = await app.As("priya");

        var outcome = await desk.Query.Commands.AddNote(
            new()
            {
                ClaimId = Stories.Burglary(app),
                Text = "Looking into this one."
            });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(outcome.Error).IsEqualTo("The command's target was not found.");
    }

    [Test]
    public async Task LegalAdviceIsWrittenByThoseWhoMayReadIt()
    {
        var app = await commands.Value;
        var claim = Stories.Roof(app);

        var adjuster = await app.As("priya");
        var refused = await Assert.ThrowsAsync<ScryPermissionException>(
            () => adjuster.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Counsel advises settling.", Privileged = true}));
        await Assert.That(refused!.Message).IsEqualTo("Legal advice is recorded by a supervisor or the fraud team.");

        var supervisor = await app.As("marcus");
        var written = await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Counsel advises settling.", Privileged = true});
        await Assert.That(written.Status).IsEqualTo(ScryCommandStatus.Completed);

        // Written, and still not hers to read.
        var hers = await Scry.Linq.ScryQueryableExtensions.CountAsync(
            adjuster.Query.ClaimNote.Where(_ => _.ClaimId == claim && _.Text == "Counsel advises settling."));
        await Assert.That(hers).IsEqualTo(0);
    }

    [Test]
    public async Task APaymentPastTheReserveIsRefusedAtItsAmount()
    {
        var app = await commands.Value;
        var desk = await app.As("marcus");

        // The car's claim is settled; the burglary holds £12,000.
        var outcome = await desk.Query.Commands.ProposePayment(
            new()
            {
                ClaimId = Stories.Burglary(app),
                Amount = 20_000m,
                Payee = "Celia Marsh"
            });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        var error = outcome.Errors.Single();
        await Assert.That(error.Member).IsEqualTo(nameof(ProposePayment.Amount));
        await Assert.That(error.Message).Contains("past the reserve of £12,000");
    }

    // begin-snippet: brindleReopenTest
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
    // end-snippet

    [Test]
    public async Task ACustomerWithdrawsTheirOwnClaimAndNobodyElses()
    {
        var app = await commands.Value;
        var customer = await app.As("harriet");
        var hers = Seeded.OpenClaimOf(app, "harriet", except: Stories.Roof(app));

        var outcome = await customer.Query.Commands.WithdrawClaim(new() {Id = hers, Reason = "Found the bicycle in the shed."});
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);

        var another = await customer.Query.Commands.WithdrawClaim(new() {Id = Stories.Kitchen(app), Reason = "Not mine to withdraw."});
        await Assert.That(another.Error).IsEqualTo("The command's target was not found.");

        // And a claim that is closed is refused with the reason, since she can read it.
        var again = await customer.Query.Commands.WithdrawClaim(new() {Id = hers, Reason = "Withdrawn a second time."});
        await Assert.That(again.Error).IsEqualTo("It is already closed.");
    }
}
