using System.Linq.Expressions;

/// <summary>
/// The claims the seed tells a story with, which are there at every size of seed. A test that is
/// about one of them finds it by what it is, since its id is whatever the seed came to.
/// </summary>
static class Stories
{
    /// <summary>Harriet's roof: in Priya's region, with a job out to Tomas's firm.</summary>
    public static int Roof(BrindleApp app) =>
        Find(app, _ => _.Summary == "Roof tiles lifted in overnight gale" && _.ClaimedAmount == 4_800 && _.Reserve == 4_200);

    /// <summary>Harriet's car: settled, with a third party and a payment that went out.</summary>
    public static int Car(BrindleApp app) =>
        Find(app, _ => _.Summary == "Rear-ended at traffic lights" && _.ClaimedAmount == 2_350 && _.Reserve == 2_100);

    /// <summary>Edwin's kitchen: over Priya's authority, with a privileged note and a proposed payment.</summary>
    public static int Kitchen(BrindleApp app) =>
        Find(app, _ => _.Summary == "Kitchen fire from chip pan" && _.ClaimedAmount == 18_500 && _.Reserve == 16_000);

    /// <summary>Celia's burglary: in the South, and the one the fraud screen flagged.</summary>
    public static int Burglary(BrindleApp app) =>
        Find(app, _ => _.Summary == "Jewellery and laptop stolen while away" && _.ClaimedAmount == 23_900 && _.FraudScore == 87);

    /// <summary>
    /// A claim closed long enough ago to have been archived, with notes on its file. The first of
    /// them, read past the filter that hides it from everything else here.
    /// </summary>
    public static int Archived(BrindleApp app)
    {
        using var context = app.NewContext();
        return Unfiltered(context)
            .Where(_ => _.Archived && _.Notes.Any())
            .OrderBy(_ => _.Id)
            .Select(_ => _.Id)
            .First();
    }

    /// <summary>How many claims there are, archived or not.</summary>
    public static int EveryClaim(BrindleApp app)
    {
        using var context = app.NewContext();
        return Unfiltered(context).Count();
    }

    // Named in full: Scry has an IgnoreQueryFilters of its own, for a client's query.
    static IQueryable<Brindle.Model.Claim> Unfiltered(Brindle.Model.ClaimsContext context) =>
        Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(context.Claims);

    /// <summary>The number a claim goes by, which is what a person would type to find it.</summary>
    public static string Number(BrindleApp app, int id)
    {
        using var context = app.NewContext();
        return context.Claims.Where(_ => _.Id == id).Select(_ => _.Number).Single();
    }

    static int Find(BrindleApp app, Expression<Func<Brindle.Model.Claim, bool>> story)
    {
        using var context = app.NewContext();
        return context.Claims.Where(story).Select(_ => _.Id).Single();
    }
}
