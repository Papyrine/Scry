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

    /// <summary>
    /// Finds every story before a test changes one. A class that writes calls this as its app
    /// starts: a story is known by its figures, and a command moves them.
    /// </summary>
    public static BrindleApp Remember(BrindleApp app)
    {
        Roof(app);
        Car(app);
        Kitchen(app);
        Burglary(app);
        return app;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(BrindleApp, string), int> found = new();

    static int Find(
        BrindleApp app,
        Expression<Func<Brindle.Model.Claim, bool>> story,
        [System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
        found.GetOrAdd(
            (app, name),
            _ =>
            {
                using var context = app.NewContext();
                return context.Claims.Where(story).Select(claim => claim.Id).Single();
            });
}

/// <summary>Rows the command tests act on, found by what they are.</summary>
static class Seeded
{
    public static string PolicyOf(BrindleApp app, int claim)
    {
        using var context = app.NewContext();
        return context.Claims.Where(_ => _.Id == claim).Select(_ => _.Policy!.Number).Single();
    }

    public static int RegionOtherThan(BrindleApp app, int region)
    {
        using var context = app.NewContext();
        return context.Regions.Where(_ => _.Id != region).OrderBy(_ => _.Id).Select(_ => _.Id).First();
    }

    public static int ProposedPayment(BrindleApp app, int claim)
    {
        using var context = app.NewContext();
        return context.Payments
            .Where(_ => _.ClaimId == claim && _.Status == Brindle.Model.PaymentStatus.Proposed)
            .Select(_ => _.Id)
            .Single();
    }

    public static int Staff(BrindleApp app, string login)
    {
        using var context = app.NewContext();
        return context.Staff.Where(_ => _.Login == login).Select(_ => _.Id).Single();
    }

    /// <summary>An open claim of a customer's, other than one a story is told about.</summary>
    public static int OpenClaimOf(BrindleApp app, string login, int except)
    {
        using var context = app.NewContext();
        return context.Claims
            .Where(_ => _.Policy!.Policyholder!.Login == login && _.Id != except)
            .Where(_ => _.Status == Brindle.Model.ClaimStatus.Lodged || _.Status == Brindle.Model.ClaimStatus.Assessing)
            .OrderBy(_ => _.Id)
            .Select(_ => _.Id)
            .First();
    }

    /// <summary>Another adjuster who is working, in the same region as that one.</summary>
    public static int ColleagueOf(BrindleApp app, string login)
    {
        using var context = app.NewContext();
        var region = context.Staff.Where(_ => _.Login == login).Select(_ => _.RegionId).Single();
        return context.Staff
            .Where(_ => _.Login != login && _.RegionId == region && _.Active && _.Role == Brindle.Model.StaffRole.Adjuster)
            .OrderBy(_ => _.Id)
            .Select(_ => _.Id)
            .First();
    }

    /// <summary>A payment put on a claim's file as proposed, for a test that needs one nobody approved.</summary>
    public static int NewPayment(BrindleApp app, int claim)
    {
        using var context = app.NewContext();
        var payment = new Brindle.Model.Payment
        {
            ClaimId = claim,
            Amount = 250,
            Payee = "A payee",
            Status = Brindle.Model.PaymentStatus.Proposed,
            ProposedAt = Brindle.Database.Seed.ReferenceTime
        };
        context.Payments.Add(payment);
        context.SaveChanges();
        return payment.Id;
    }
}
