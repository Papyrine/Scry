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
            // The same person at two browsers. The first asks everything before it is counted: the
            // first time a server is asked anything it also reads what it then keeps.
            var before = await app.As(login, new());
            var desk = await app.As(login, new());
            var claim = Stories.Kitchen(app);
            var start = await before.Scry.StartBoard(before.Query, new());

            lines.Add($"As {login}");
            await Page("The workboard's top", _ => _.Scry.StartBoard(_.Query, new()));
            await Page("The workboard's next page", _ => _.Query.MoreOfBoard(new(), start.Page.Cursor!));
            await Page("A claim's file, every part", _ => _.Scry.ReadClaimFile(_.Query, claim, ClaimParts.All));
            await Page("The dashboard", _ => _.Scry.ReadDashboard(_.Query, Seed.ReferenceTime));
            await Page("The regions", _ => new ReferenceData(_.Query).Regions());
            await Cost("A note added", _ => _.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Called the customer back."}));

            async Task Page(string what, Func<Desk, Task> ask)
            {
                await ask(before);
                await Cost(what, ask);
                await Cost("  come back to, with nothing changed", ask);
            }

            async Task Cost(string what, Func<Desk, Task> ask)
            {
                desk.Traffic.Clear();
                var sent = app.Statements().Count;
                await ask(desk);
                var requests = desk.Traffic.Requests;
                var queries = requests.Sum(_ => _.Batch.Count == 0 ? 1 : _.Batch.Count);
                var statuses = string.Join(" and ", desk.Traffic.Statuses.Order());
                lines.Add($"  {what}: {statuses} for {queries} asked, {app.Statements().Count - sent} to the database");
            }
        }

        await Verify(string.Join('\n', lines));
    }
    // end-snippet
}
