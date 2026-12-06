/// <summary>
/// A row reason expression may read the row to choose between its reasons. What it answers with is made
/// of literals and values the policy worked out first — chosen between, joined, or listed — and, as a
/// piece of a joined reason, the row's own string members, which are read as a query reads them.
/// </summary>
public class RefusalReasonsTests
{
    [Test]
    public async Task LiteralsChosenBetweenAreAllowed()
    {
        var decision = Decide(_ => _.Name == "Late" ? "It runs past midnight." : null);

        await Assert.That(decision.Reads).IsEmpty();
    }

    [Test]
    public async Task ACapturedLocalIsAllowed()
    {
        var reason = "Worked out before the expression.";

        var decision = Decide(_ => _.Name == "" ? reason : null);

        await Assert.That(decision.Reads).IsEmpty();
    }

    [Test]
    public async Task NoReasonAtAllIsAllowed()
    {
        var decision = Decide(_ => null);

        await Assert.That(decision.Reads).IsEmpty();
    }

    [Test]
    public async Task PhrasesJoinedAreAllowed()
    {
        var late = "past midnight";

        var decision = Decide(_ => _.Name == "Late" ? "It runs " + late + (_.Name.Length > 4 ? " on a long night." : ".") : null);

        await Assert.That(decision.Reads).IsEmpty();
    }

    [Test]
    public async Task AListIsAllowed()
    {
        var decision = Decide(_ => ScryReasons.List("Missing: ", ", ", _.Name == "" ? "a name" : null, _.Signature.Length == 0 ? "a signature" : null));

        await Assert.That(decision.Reads).IsEmpty();
    }

    // Read off the row as a piece of a join, and named, so the server can read it as a query would.
    [Test]
    public async Task AMemberOfTheRowJoinedIsAllowed()
    {
        var decision = Decide(_ => _.Name == "Late" ? "'" + _.Name + "' runs past midnight." : null);

        await Assert.That(decision.Reads.Select(_ => _.Name)).IsEquivalentTo(["Name"]);
    }

    [Test]
    public async Task AMemberJoinedInsideAListIsAllowed()
    {
        var decision = Decide(_ => ScryReasons.List("", "; ", _.Name == "Late" ? "'" + _.Name + "' runs late" : null));

        await Assert.That(decision.Reads.Select(_ => _.Name)).IsEquivalentTo(["Name"]);
    }

    [Test]
    public async Task StringConcatIsAJoinToo()
    {
        var decision = Decide(_ => string.Concat("'", _.Name, "' is ", "late."));

        await Assert.That(decision.Reads.Select(_ => _.Name)).IsEquivalentTo(["Name"]);
    }

    // Never null where it is a reason of its own, so whether the row is refused cannot turn on a value
    // its mask hides.
    [Test]
    public Task AMemberReadWholeIsRefused() =>
        Refused(_ => _.Name, "with a reason that is 'Name' read straight off the row");

    [Test]
    public Task AMemberThatIsNoStringIsRefused() =>
        Refused(_ => "It began " + _.Stamped, "with a reason that joins 'Stamped', a DateTimeOffset");

    [Test]
    public Task AReasonACallMakesIsRefused() =>
        Refused(_ => _.Name == "Late" ? _.Name.ToUpper() : null, "with a reason built from what the query reads");

    [Test]
    public Task AJoinedCallIsRefused() =>
        Refused(_ => "It is " + _.Name.ToUpper(), "with a reason built from what the query reads");

    [Test]
    public async Task AReasonReadThroughANavigationIsRefused()
    {
        Expression<Func<Notice, string?>> reasons = _ => "It is on " + _.Board!.Name;

        var exception = Assert.Throws<Exception>(() => RefusalReasons.Decide(reasons, typeof(PinPolicy), typeof(Pin), "Capability"));

        await Assert.That(exception.Message).Contains("with a reason that reads 'Board.Name' through a navigation");
    }

    [Test]
    public Task AListOfItemsMadeBeforeIsRefused()
    {
        var items = new[] {"a name"};
        return Refused(_ => ScryReasons.List("Missing: ", ", ", items), "that lists items made before the expression");
    }

    [Test]
    public Task AListWhosePrefixIsReadFromTheRowIsRefused() =>
        Refused(_ => ScryReasons.List(_.Name, ", ", "late"), "with a reason built from what the query reads");

    static RowDecision Decide(Expression<Func<Shift, string?>> reasons) =>
        RefusalReasons.Decide(reasons, typeof(CloseShiftPolicy), typeof(CloseShift));

    static async Task Refused(Expression<Func<Shift, string?>> reasons, string message)
    {
        var exception = Assert.Throws<Exception>(() => Decide(reasons));

        await Assert.That(exception.Message).Contains(message);
    }
}
