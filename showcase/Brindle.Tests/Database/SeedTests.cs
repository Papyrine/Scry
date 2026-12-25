using Microsoft.EntityFrameworkCore;

/// <summary>
/// Every other snapshot in this project rests on the seed writing the same rows each time. This is
/// the one that says so directly, so that a seed that moved fails here, with the reason, and not as
/// thirty unrelated differences elsewhere.
/// </summary>
public class SeedTests
{
    [Test]
    public async Task TheSeedWritesTheSameRowsEveryTime()
    {
        var app = await SharedApp.Instance;
        await using var context = app.NewContext();

        // Past the archived filter: this counts what is in the table, not what a list shows.
        var claims = context.Claims.IgnoreQueryFilters();
        var byStatus = await claims
            .GroupBy(_ => _.Status)
            .Select(_ => new {Status = _.Key, Count = _.Count()})
            .OrderBy(_ => _.Status)
            .ToListAsync();
        var newest = await claims
            .OrderByDescending(_ => _.Id)
            .Take(5)
            .Select(_ => new {_.Number, _.Status, _.Summary, _.ClaimedAmount, _.Reserve, _.LodgedAt, _.DueAt})
            .ToListAsync();

        // A status is written as its name: Verify leaves a default value out of a snapshot, and the
        // first status is one.
        var summary = new
        {
            Regions = await context.Regions.CountAsync(),
            CoverTypes = await context.CoverTypes.CountAsync(),
            Staff = await context.Staff.CountAsync(),
            Suppliers = await context.Suppliers.CountAsync(),
            Policyholders = await context.Policyholders.CountAsync(),
            Policies = await context.Policies.CountAsync(),
            Claims = await claims.CountAsync(),
            Archived = await claims.CountAsync(_ => _.Archived),
            Notes = await context.ClaimNotes.IgnoreQueryFilters().CountAsync(),
            Documents = await context.ClaimDocuments.IgnoreQueryFilters().CountAsync(),
            Payments = await context.Payments.IgnoreQueryFilters().CountAsync(),
            Parties = await context.Parties.IgnoreQueryFilters().CountAsync(),
            Jobs = await context.RepairJobs.IgnoreQueryFilters().CountAsync(),
            Delegations = await context.Delegations.CountAsync(),
            ByStatus = byStatus.Select(_ => $"{_.Status}: {_.Count}"),
            Newest = newest.Select(_ => new {_.Number, Status = _.Status.ToString(), _.Summary, _.ClaimedAmount, _.Reserve, _.LodgedAt, _.DueAt})
        };

        // Dates are kept as written: they are the seed's, counted back from a fixed clock.
        await Verify(summary).DontScrubDateTimes();
    }

    [Test]
    public async Task TheWorkloadViewAgreesWithTheClaimsItSummarises()
    {
        var app = await SharedApp.Instance;
        await using var context = app.NewContext();

        var view = await context.RegionWorkloads
            .OrderBy(_ => _.Region)
            .Select(_ => new {_.Region, _.Open, _.Unassigned, _.Reserve})
            .ToListAsync();

        var open = new[] {Brindle.Model.ClaimStatus.Lodged, Brindle.Model.ClaimStatus.Assessing, Brindle.Model.ClaimStatus.Approved};
        var counted = await context.Claims
            .Where(_ => open.Contains(_.Status))
            .GroupBy(_ => _.Region!.Name)
            .Select(_ => new
            {
                Region = _.Key,
                Open = _.Count(),
                Unassigned = _.Count(claim => claim.AdjusterId == null),
                Reserve = _.Sum(claim => claim.Reserve)
            })
            .OrderBy(_ => _.Region)
            .ToListAsync();

        await Assert.That(view.Count).IsEqualTo(4);
        foreach (var line in counted)
        {
            var row = view.Single(_ => _.Region == line.Region);
            await Assert.That(row.Open).IsEqualTo(line.Open);
            await Assert.That(row.Unassigned).IsEqualTo(line.Unassigned);
            await Assert.That(row.Reserve).IsEqualTo(line.Reserve);
        }
    }
}
