using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

/// <summary>
/// A capability not tied to a command: an untargeted one is read beside the commands in the capabilities
/// read, a targeted one also as <c>Can{Name}</c> and <c>WhyNot{Name}</c> on its target's rows, both
/// decided by the capability's policy, whether or not the host serves commands.
/// </summary>
public class CapabilityTests
{
    public class BoardModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public bool CanPin { get; init; }
        public string? WhyNotPin { get; init; }
    }

    static string[] boardMembers = ["Id", "Name", "CanPin", "WhyNotPin"];

    // Commands off: a capability sends nothing, so is decided without them.
    static ScryProcessor processor = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowIgnoringQueryFilters();
        });

    // begin-snippet: addCapabilityPolicy
    static ScryProcessor replaced = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AddCapabilityPolicy<Pin, NoPinning>();
        });
    // end-snippet

    [Test]
    public async Task ACallerWithTheCapabilityIsToldSo()
    {
        await using var context = TestContext.CreateSeeded();

        var capabilities = processor.Capabilities(context, Grant(true), new HeaderDictionary());

        using (Assert.Multiple())
        {
            await Assert.That(capabilities.Commands).IsEquivalentTo(["Pin", "ViewArchive"], CollectionOrdering.Matching);
            await Assert.That(capabilities.Refused).IsNull();
        }
    }

    [Test]
    public async Task ACallerWithoutTheCapabilityIsToldWhyNot()
    {
        await using var context = TestContext.CreateSeeded();

        var capabilities = processor.Capabilities(context, Grant(false), new HeaderDictionary());

        using (Assert.Multiple())
        {
            await Assert.That(capabilities.Commands).IsEmpty();
            await Assert.That(capabilities.Refused!.Select(_ => (_.Command, _.Reason)))
                .IsEquivalentTo(
                    [
                        ("Pin", "Only an archivist may pin a board."),
                        ("ViewArchive", "Only an archivist may view the archive.")
                    ],
                    CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ATargetedCapabilityIsDecidedRowByRow()
    {
        await using var context = TestContext.CreateSeeded();

        // begin-snippet: targetedCapabilityUsage
        var boards = await Boards(processor, context, Grant(true))
            .IgnoreQueryFilters()
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, _.CanPin, _.WhyNotPin})
            .ToListAsync();
        // end-snippet

        await Assert.That(boards.Select(_ => (_.Name, _.CanPin, _.WhyNotPin)))
            .IsEquivalentTo(
                [
                    ("Attic", false, "An archived board cannot be pinned."),
                    ("Lobby", true, null),
                    ("Staff", false, "A private board cannot be pinned.")
                ],
                CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACallerRefusedOutrightIsRefusedOnEveryRow()
    {
        await using var context = TestContext.CreateSeeded();

        var boards = await Boards(processor, context, Grant(false))
            .IgnoreQueryFilters()
            .Select(_ => new {_.CanPin, _.WhyNotPin})
            .ToListAsync();

        await Assert.That(boards.Select(_ => (_.CanPin, _.WhyNotPin!)))
            .IsEquivalentTo(
                [
                    (false, "Only an archivist may pin a board."),
                    (false, "Only an archivist may pin a board."),
                    (false, "Only an archivist may pin a board.")
                ],
                CollectionOrdering.Matching);
    }

    // Read in the database, as any member is: a filter on it narrows the rows there.
    [Test]
    public async Task ACapabilityIsAMemberLikeAnyOther()
    {
        await using var context = TestContext.CreateSeeded();

        var pinnable = await Boards(processor, context, Grant(true))
            .IgnoreQueryFilters()
            .Where(_ => _.CanPin)
            .Select(_ => new {_.Name})
            .ToListAsync();
        var refused = await Boards(processor, context, Grant(true))
            .IgnoreQueryFilters()
            .CountAsync(_ => _.WhyNotPin != null);

        using (Assert.Multiple())
        {
            await Assert.That(pinnable.Select(_ => _.Name)).IsEquivalentTo(["Lobby"]);
            await Assert.That(refused).IsEqualTo(2);
        }
    }

    [Test]
    public async Task AHostPolicyReplacesTheModels()
    {
        await using var context = TestContext.CreateSeeded();

        var boards = await Boards(replaced, context, Grant(true))
            .Select(_ => new {_.CanPin, _.WhyNotPin})
            .ToListAsync();
        var capabilities = replaced.Capabilities(context, Grant(true), new HeaderDictionary());

        using (Assert.Multiple())
        {
            await Assert.That(boards.Select(_ => (_.CanPin, _.WhyNotPin!))).IsEquivalentTo([(false, NoPinning.Reason)]);
            await Assert.That(capabilities.Commands).IsEquivalentTo(["ViewArchive"]);
            await Assert.That(capabilities.Refused!.Select(_ => (_.Command, _.Reason))).IsEquivalentTo([("Pin", NoPinning.Reason)]);
        }
    }

    [Test]
    public async Task AReasonReadFromTheRowIsRefused()
    {
        var reading = ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.AddCapabilityPolicy<Pin, NamingPolicy>();
            });
        await using var context = TestContext.CreateSeeded();

        var exception = await Assert.ThrowsAsync<Exception>(
            () => Boards(reading, context, Grant(true))
                .Select(_ => new {_.WhyNotPin})
                .ToListAsync());

        await Assert.That(exception!.ToString()).Contains("Capability policy 'NamingPolicy' answers RefuseRow for 'Pin' with a reason that is 'Name' read straight off the row");
    }

    // A capability's reasons are held to a command's rules, so may name the row they are about.
    [Test]
    public async Task AReasonMayNameItsRow()
    {
        var naming = ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.AllowIgnoringQueryFilters();
                options.AddCapabilityPolicy<Pin, NamedPinPolicy>();
            });
        await using var context = TestContext.CreateSeeded();

        var boards = await Boards(naming, context, Grant(true))
            .IgnoreQueryFilters()
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, _.CanPin, _.WhyNotPin})
            .ToListAsync();

        await Assert.That(boards.Select(_ => (_.Name, _.CanPin, _.WhyNotPin)))
            .IsEquivalentTo(
                [
                    ("Attic", false, "'Attic' is archived."),
                    ("Lobby", true, null),
                    ("Staff", false, "'Staff' is private, and kept off the front page.")
                ],
                CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARegistrationForAClassThatIsNoCapabilityIsRefused()
    {
        var exception = Assert.Throws<Exception>(
            () => ScryProcessor.Create<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.AddCapabilityPolicy<Holiday, HolidayCapabilityPolicy>();
                }));

        await Assert.That(exception.Message).Contains("A capability policy is registered for 'Holiday', which carries no [Capability]");
    }

    // A source carrying a capability answers by who asked, so caching it by URL needs to know who that was.
    [Test]
    public async Task ACapabilityMakesItsTargetDependOnTheCaller()
    {
        var options = new ScryOptions(typeof(TestContext));
        options.AddPocoSource<Holiday>(_ => Holiday.Seed());

        var dependence = Schema.Build(options).CallerDependentSources.Single(_ => _.Source == "Board");

        await Assert.That(dependence.Why).IsEqualTo("carries a capability decided by a policy, so its rows depend on who asked");
    }

    // The route is mapped where commands are off: what a caller may do is read whether or not it may send anything.
    [Test]
    public async Task TheCapabilitiesReadIsMappedWithCommandsOff()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddScoped(_ => TestContext.CreateSeeded());
        builder.Services.AddSingleton(new Archivist {Allowed = true});
        builder.Services.AddScry<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowUnmappedSources = true;
        });
        await using var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        using var http = app.GetTestClient();

        var capabilities = JsonSerializer.Deserialize<CommandCapabilities>(await http.GetStringAsync("/api/query/capabilities"), ScryJson.Options);
        using var command = await http.PostAsync("/api/query/command", new StringContent("{}"));

        using (Assert.Multiple())
        {
            await Assert.That(capabilities!.Commands).IsEquivalentTo(["Pin", "ViewArchive"], CollectionOrdering.Matching);
            await Assert.That(command.StatusCode).IsEqualTo(System.Net.HttpStatusCode.NotFound);
        }
    }

    static IServiceProvider Grant(bool allowed) =>
        new ServiceCollection()
            .AddSingleton(new Archivist {Allowed = allowed})
            .BuildServiceProvider();

    static IQueryable<BoardModel> Boards(ScryProcessor processor, TestContext context, IServiceProvider services) =>
        new ScryClient((request, _) => Task.FromResult(processor.Execute(request, context, services)))
            .Source<BoardModel>("Board", boardMembers);
}

public sealed class NoPinning :
    ICapabilityPolicy<Pin>
{
    public const string Reason = "Pinning is switched off.";

    public string? Refuse(ScryPolicyContext context) =>
        Reason;
}

/// <summary>Gives each row's own name as its reason, which is refused: a reason is never read from a row.</summary>
public sealed class NamingPolicy :
    ICapabilityPolicy<Pin, Board>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Board, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Name;
}

public sealed class NamedPinPolicy :
    ICapabilityPolicy<Pin, Board>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Board, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Archived
            ? "'" + _.Name + "' is archived."
            : _.Private
                ? string.Concat("'", _.Name, "' is private, ", "and kept off the front page.")
                : null;
}

public sealed class HolidayCapabilityPolicy :
    ICapabilityPolicy<Holiday>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;
}
