/// <summary>
/// A row reason expression may read the row to choose between its reasons, but every reason it can
/// answer with is a literal or a value the policy worked out first. A reason built from the row would
/// carry text from a row read through no row policy.
/// </summary>
public class RefusalReasonsTests
{
    [Test]
    public async Task LiteralsChosenBetweenAreAllowed()
    {
        Expression<Func<Shift, string?>> reasons = _ => _.Name == "Late" ? "It runs past midnight." : null;

        RefusalReasons.Ensure(reasons, typeof(CloseShiftPolicy), typeof(CloseShift));

        await Assert.That(reasons).IsNotNull();
    }

    [Test]
    public async Task ACapturedLocalIsAllowed()
    {
        var reason = "Worked out before the expression.";
        Expression<Func<Shift, string?>> reasons = _ => _.Name == "" ? reason : null;

        RefusalReasons.Ensure(reasons, typeof(CloseShiftPolicy), typeof(CloseShift));

        await Assert.That(reasons).IsNotNull();
    }

    [Test]
    public async Task NoReasonAtAllIsAllowed()
    {
        Expression<Func<Shift, string?>> reasons = _ => null;

        RefusalReasons.Ensure(reasons, typeof(CloseShiftPolicy), typeof(CloseShift));

        await Assert.That(reasons).IsNotNull();
    }

    [Test]
    public Task AReasonReadFromTheRowIsRefused() =>
        Refused(_ => _.Name);

    [Test]
    public Task AReasonBuiltFromTheRowIsRefused() =>
        Refused(_ => _.Name == "Late" ? "It is " + _.Name : null);

    [Test]
    public Task AReasonACallMakesIsRefused() =>
        Refused(_ => _.Name == "Late" ? _.Name.ToUpper() : null);

    // A captured local is allowed; a member read off the row is not, however deep it starts.
    [Test]
    public Task AReasonReadThroughTheRowIsRefused() =>
        Refused(_ => _.Name.Length > 3 ? _.Day.ToString() : null);

    static async Task Refused(Expression<Func<Shift, string?>> reasons)
    {
        var exception = Assert.Throws<Exception>(() => RefusalReasons.Ensure(reasons, typeof(CloseShiftPolicy), typeof(CloseShift)));

        await Assert.That(exception.Message).Contains("with a reason built from what the query reads");
    }
}
