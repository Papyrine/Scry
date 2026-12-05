/// <summary>
/// Refusal reasons built from the row: fixed phrases a condition chooses, listed, and the row's own
/// members joined into the text. Each member is read as a query of it would be — allow-listed, under
/// its mask — and a refusal that can show one is put on the disclosure audit's record before it is told.
/// </summary>
public class RowBuiltReasonTests
{
    const string blank = "Complete the following before submitting: ";

    [Test]
    public async Task EveryRowSaysWhy()
    {
        await using var host = await Start("RowReasonsRows");

        var rows = await Query(host);

        await Assert.That(rows.Select(_ => (_.Title, _.CanSubmitReport, _.WhyNotSubmitReport)))
            .IsEquivalentTo(
                [
                    ("Done", true, (string?) null),
                    ("Empty", false, blank + "Scope, Current state, Outlook"),
                    ("Ends", false, blank + "Scope, Outlook"),
                    ("Middle", false, blank + "Current state"),
                    ("Sent", false, "'Sent' has been submitted already.")
                ],
                CollectionOrdering.Matching);
    }

    // The row a send is refused for is read once, with its reason, and told the reason its row reads.
    [Test]
    public async Task ASendIsToldWhatItsRowReads()
    {
        await using var host = await Start("RowReasonsSend");

        var sent = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Sent")}));
        var ends = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Ends")}));
        var done = await host.Send("SubmitReport", new {id = Id(host, "Done")});

        using (Assert.Multiple())
        {
            await Assert.That(sent!.Message).IsEqualTo("'Sent' has been submitted already.");
            await Assert.That(ends!.Message).IsEqualTo(blank + "Scope, Outlook");
            await Assert.That(done[^1].Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // The reviewer is masked. A caller its policy does not show it to reads the reason with nothing where
    // the name would be, and is refused all the same: a joined reason is never null, so the mask cannot
    // decide whether the row is refused.
    [Test]
    public async Task AMaskedMemberIsShownOnlyWhereItsMaskShowsIt()
    {
        var desk = new ReviewDesk();
        await using var host = await Start(
            "RowReasonsMasked",
            _ => _.AddCommandPolicy<SubmitReport, ReviewerReasonsPolicy>(),
            _ => _.AddSingleton(desk));

        var hidden = (await Query(host)).Single(_ => _.Title == "Sent");
        var hiddenSend = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Sent")}));
        desk.Allowed = true;
        var shown = (await Query(host)).Single(_ => _.Title == "Sent");
        var shownSend = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Sent")}));

        using (Assert.Multiple())
        {
            await Assert.That((hidden.CanSubmitReport, hidden.WhyNotSubmitReport)).IsEqualTo((false, "'Sent' is with  for review."));
            await Assert.That(hiddenSend!.Message).IsEqualTo("'Sent' is with  for review.");
            await Assert.That((shown.CanSubmitReport, shown.WhyNotSubmitReport)).IsEqualTo((false, "'Sent' is with Dana for review."));
            await Assert.That(shownSend!.Message).IsEqualTo("'Sent' is with Dana for review.");
        }
    }

    // What the database is asked: each list item present where its condition holds, the separator only
    // after one that was, each joined value read as empty where it is null, and every phrase a parameter.
    [Test]
    public async Task TheDatabaseReadsTheReasonAsItIsWritten()
    {
        await using var host = await Start("RowReasonsSql");
        await using var context = host.Database.NewDbContext();
        var request = translator
            .Source<ReportModel>("Report", reportMembers)
            .Select(_ => new {_.CanSubmitReport, _.WhyNotSubmitReport})
            .ToScryRequest();

        var sql = host.Processor.ToQueryString(request, context, host.Services);

        await Verify(sql);
    }

    [Test]
    public async Task ThePolicyIsProbedAtStartup()
    {
        await using var host = await Start("RowReasonsProbe");
        await using var context = host.Database.NewDbContext();

        host.Processor.ProbeCommandPolicies(context, host.Services);
    }

    // A member kept from every query is kept from every reason: the policy's mistake, so the server's
    // failure, and found at startup where the server probes its policies.
    [Test]
    public async Task AMemberNoQueryMayReadIsNeverShown()
    {
        await using var host = await Start("RowReasonsHidden", _ => _.AddCommandPolicy<SubmitReport, NotesReasonsPolicy>());
        await using var context = host.Database.NewDbContext();
        var request = translator
            .Source<ReportModel>("Report", reportMembers)
            .Select(_ => new {_.WhyNotSubmitReport})
            .ToScryRequest();

        var query = Assert.ThrowsExactly<Exception>(() => host.Processor.ToQueryString(request, context, host.Services));
        var probe = Assert.ThrowsExactly<Exception>(() => host.Processor.ProbeCommandPolicies(context, host.Services));

        using (Assert.Multiple())
        {
            await Assert.That(query.Message).StartsWith("A refusal reason shows 'Notes' of 'Report', which no query of it may read.");
            await Assert.That(probe.Message).StartsWith("Command policy 'NotesReasonsPolicy' answers 'SubmitReport' with a refusal that cannot be shown. A refusal reason shows 'Notes'");
        }
    }

    // A refusal that can show the row is on record before it is told: the reason as content of the row
    // it was sent against, so asking who was told about that row finds it.
    [Test]
    public async Task ARefusalThatShowsTheRowIsRecorded()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsRecorded", _ => _.UseDisclosureAudit(store));
        var id = Id(host, "Sent");

        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id}, caller: Disclosures.Caller));

        var refusal = (await store.Reconstruct((await Disclosures.Events(store)).Single().Event.Id))!;
        var unit = refusal.Units.Single();
        using (Assert.Multiple())
        {
            await Assert.That(refusal.Event.Kind).IsEqualTo(ScryDisclosureKind.Refusal);
            await Assert.That(refusal.Close!.Outcome).IsEqualTo(ScryDisclosureOutcome.Released);
            await Assert.That(unit.Content.Kind).IsEqualTo(ScryDisclosureContentKind.Refusal);
            await Assert.That(Encoding.UTF8.GetString(unit.Content.Bytes.Span)).IsEqualTo("\"\\u0027Sent\\u0027 has been submitted already.\"");
            await Assert.That(unit.Entities.Select(Disclosures.Row)).IsEquivalentTo([$"Report[{id}] via target"]);
            await Assert.That((await store.ReceiversOf("Report", [id]).ToListAsync()).Single().Event.Caller).IsEqualTo(Disclosures.Caller);
        }
    }

    // Whether a policy's reasons can show the row is known of the policy, not of the reason one row got:
    // a refusal from it is recorded even where the reason it chose is fixed text.
    [Test]
    public async Task EveryRefusalOfAPolicyThatCanShowTheRowIsRecorded()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsRecordedList", _ => _.UseDisclosureAudit(store));

        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Ends")}, caller: Disclosures.Caller));

        var refusal = (await store.Reconstruct((await Disclosures.Events(store)).Single().Event.Id))!;
        await Assert.That(Encoding.UTF8.GetString(refusal.Units.Single().Content.Bytes.Span)).IsEqualTo($"\"{blank}Scope, Outlook\"");
    }

    // Fixed text shows nothing of the row, and a refusal of that kind was never recorded.
    [Test]
    public async Task ARefusalOfFixedTextIsNotRecorded()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start(
            "RowReasonsFixed",
            _ =>
            {
                _.UseDisclosureAudit(store);
                _.AddCommandPolicy<SubmitReport, FixedReasonsPolicy>();
            });

        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Sent")}, caller: Disclosures.Caller));

        await Assert.That(await Disclosures.Events(store)).IsEmpty();
    }

    // A member the host left out of the record is not kept in it: the reason is recorded by a marker,
    // still naming the row.
    [Test]
    public async Task AReasonShowingAMemberLeftOutIsRecordedByAMarker()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsLeftOut", _ => _.UseDisclosureAudit(store, _ => _.Exclude<Report>(_ => _.Title)));
        var id = Id(host, "Sent");

        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id}, caller: Disclosures.Caller));

        var unit = (await store.Reconstruct((await Disclosures.Events(store)).Single().Event.Id))!.Units.Single();
        using (Assert.Multiple())
        {
            await Assert.That(unit.Content.Kind).IsEqualTo(ScryDisclosureContentKind.LeftOut);
            await Assert.That(Encoding.UTF8.GetString(unit.Content.Bytes.Span)).IsEqualTo("""{"$excluded":true}""");
            await Assert.That(unit.Entities.Select(Disclosures.Row)).IsEquivalentTo([$"Report[{id}] via target"]);
        }
    }

    [Test]
    public async Task ARefusalOfASourceLeftOutIsNotRecorded()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsSourceLeftOut", _ => _.UseDisclosureAudit(store, _ => _.Exclude<Report>()));

        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("SubmitReport", new {id = Id(host, "Sent")}, caller: Disclosures.Caller));

        await Assert.That(await Disclosures.Events(store)).IsEmpty();
    }

    // A query reading a reason that shows the row reads the member it shows, as returned.
    [Test]
    public async Task AQueryReadingTheReasonReadsWhatItShows()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsQueryRecorded", _ => _.UseDisclosureAudit(store));
        var request = translator
            .Source<ReportModel>("Report", reportMembers)
            .Select(_ => new {_.WhyNotSubmitReport})
            .ToScryRequest();

        await Buffered(host, request);

        var answer = (await store.Reconstruct((await Disclosures.Events(store)).Single().Event.Id))!;
        await Assert.That(answer.Shape!.Fields.Select(Disclosures.Field)).Contains("Report.Title: Returned");
    }

    // Sent as it reads; recorded with a marker where the member it shows was left out of the record.
    [Test]
    public async Task AQueryReadingAReasonThatShowsAMemberLeftOutRecordsAMarker()
    {
        var store = new ScryMemoryDisclosureStore();
        await using var host = await Start("RowReasonsQueryLeftOut", _ => _.UseDisclosureAudit(store, _ => _.Exclude<Report>(_ => _.Title)));
        var id = Id(host, "Sent");
        var request = translator
            .Source<ReportModel>("Report", reportMembers)
            .Where(_ => _.Id == id)
            .Select(_ => new {_.Id, _.WhyNotSubmitReport})
            .ToScryRequest();

        var sent = Encoding.UTF8.GetString(await Buffered(host, request));

        var answer = (await store.Reconstruct((await Disclosures.Events(store)).Single().Event.Id))!;
        using (Assert.Multiple())
        {
            await Assert.That(sent).Contains("\"whyNotSubmitReport\":\"\\u0027Sent\\u0027 has been submitted already.\"");
            await Assert.That(Encoding.UTF8.GetString(answer.Units.Single().Content.Bytes.Span)).IsEqualTo($$$"""{"id":{{{id}}},"whyNotSubmitReport":{"$excluded":true}}""");
        }
    }

    public class ReportModel
    {
        public int Id { get; init; }
        public string Title { get; init; } = null!;
        public bool CanSubmitReport { get; init; }
        public string? WhyNotSubmitReport { get; init; }
    }

    static string[] reportMembers = ["Id", "Title", "CanSubmitReport", "WhyNotSubmitReport"];

    static ScryClient translator = new((_, _) => throw new("These tests inspect the translated request; they do not send it."));

    static async Task<CommandHost> Start(string name, Action<ScryOptions>? configure = null, Action<IServiceCollection>? register = null)
    {
        var host = await CommandHost.Start(name, configure, register);
        await using var seeding = host.Database.NewDbContext();
        seeding.Reports.AddRange(
            new()
            {
                Title = "Done",
                Scope = "Two teams",
                CurrentState = "On track",
                Outlook = "Good"
            },
            new()
            {
                Title = "Empty"
            },
            new()
            {
                Title = "Ends",
                CurrentState = "Behind"
            },
            new()
            {
                Title = "Middle",
                Scope = "One team",
                Outlook = "Fair"
            },
            new()
            {
                Title = "Sent",
                Scope = "Three teams",
                CurrentState = "Ahead",
                Outlook = "Good",
                Submitted = true,
                Reviewer = "Dana",
                Notes = "Kept from every query."
            });
        await seeding.SaveChangesAsync();
        return host;
    }

    static int Id(CommandHost host, string title)
    {
        using var context = host.Database.NewDbContext();
        return context.Reports.Single(_ => _.Title == title).Id;
    }

    static async Task<List<ReportModel>> Query(CommandHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var context = host.Database.NewDbContext();
        var client = new ScryClient((request, _) => Task.FromResult(host.Processor.Execute(request, context, scope.ServiceProvider)));
        return await client
            .Source<ReportModel>("Report", reportMembers)
            .OrderBy(_ => _.Title)
            .ToListAsync();
    }

    static async Task<byte[]> Buffered(CommandHost host, QueryRequest request)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var context = host.Database.NewDbContext();
        var output = new ArrayBufferWriter<byte>();
        await host.Processor.TryExecuteBufferedAsync(
            request,
            context,
            scope.ServiceProvider,
            new HeaderDictionary(),
            new HeaderDictionary(),
            output,
            caller: Disclosures.Caller);
        return output.WrittenSpan.ToArray();
    }
}

public sealed class ReviewerReasonsPolicy :
    ICommandReasons<SubmitReport, Report>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Report, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Submitted ? "'" + _.Title + "' is with " + _.Reviewer + " for review." : null;
}

public sealed class NotesReasonsPolicy :
    ICommandReasons<SubmitReport, Report>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Report, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Submitted ? "See " + _.Notes : null;
}

public sealed class FixedReasonsPolicy :
    ICommandReasons<SubmitReport, Report>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Report, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Submitted ? "It has been submitted already." : null;
}
