using Scry.Linq;

/// <summary>
/// What each page costs: the requests it sends, the queries they carry, and the commands the database
/// is sent to answer them. None of it is a timing, so it is the same on every machine, and a change
/// that makes a page ask for more shows as a changed line to be looked at.
/// </summary>
public class BudgetTests
{
    // begin-snippet: brindleBudgets
    [Test]
    public async Task WhatEachPageCosts()
    {
        // A server of its own: the commands are counted by database, and nobody else is to be
        // asking this one anything. It keeps what it reads of the freeze throughout, and not for a
        // second: whether that ran out between two questions is the machine's doing and not a page's.
        await using var app = Stories.Remember(
            await BrindleApp.Start("Budgets", _ => _["Brindle:FreezeKeptFor"] = "01:00:00"));
        var lines = new List<string>();
        foreach (var login in new[] {"priya", "marcus"})
        {
            var desk = await app.As(login, new());
            var claim = Stories.Kitchen(app);
            var reference = new ReferenceData(desk.Query);
            var start = await desk.Scry.StartBoard(desk.Query, new());

            // A query on its own is the first thing asked whether anything has changed, and the
            // first time a server is asked that it also finds out how it may read the answer.
            await desk.Query.CoverTypes().ToListAsync();

            lines.Add($"As {login}");
            await Cost("The workboard's top", () => desk.Scry.StartBoard(desk.Query, new()));
            await Cost("The workboard's next page", () => desk.Query.MoreOfBoard(new(), start.Page.Cursor!), again: false);
            await Cost("That page, asked again with nothing changed", () => desk.Query.MoreOfBoard(new(), start.Page.Cursor!), again: false);
            await Cost("A claim's file, every part", () => desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All));
            await Cost("The dashboard", () => desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime));
            await Cost("The regions, first asked", reference.Regions, again: false);
            reference.Forget();
            await Cost("The regions, asked again with nothing changed", reference.Regions, again: false);
            await Cost(
                "A note added",
                () => desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Called the customer back."}),
                again: false);

            async Task Cost(string what, Func<Task> ask, bool again = true)
            {
                // Once before the one that is counted, where asking twice is the same question
                // twice: the first time a server is asked anything it also reads what it then keeps.
                if (again)
                {
                    await ask();
                }

                desk.Traffic.Clear();
                var before = app.Statements().Count;
                await ask();
                var requests = desk.Traffic.Requests;
                var queries = requests.Sum(_ => _.Batch.Count == 0 ? 1 : _.Batch.Count);
                var statuses = string.Join(", ", desk.Traffic.Statuses);
                lines.Add($"  {what}: {requests.Count} request ({statuses}), {queries} in it, {app.Statements().Count - before} to the database");
            }
        }

        await Verify(string.Join('\n', lines));
    }
    // end-snippet
}
