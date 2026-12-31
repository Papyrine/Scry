using Scry.Linq;

/// <summary>
/// The same queries, asked as each persona. Nothing in a query says whose rows it wants: every
/// difference between these answers was made by a row policy on the server.
/// </summary>
public class RowPolicyTests
{
    // ReSharper disable once NotAccessedPositionalProperty.Local
    sealed record Seen(string Number, string Region, string Customer);

    [Test]
    public async Task TheSameQueriesAnswerEachPersonaDifferently()
    {
        var app = await SharedApp.Instance;
        var desks = new List<object>();
        foreach (var persona in Brindle.Server.Personas.All)
        {
            var desk = await app.As(persona.Login);
            var query = desk.Query;
            var claims = await query
                .Claim
                .OrderBy(_ => _.Number)
                .Select(_ => new Seen(_.Number, _.Region!.Name, _.Policy!.Policyholder!.Name))
                .Take(200)
                .ToListAsync();

            desks.Add(
                new
                {
                    persona.Login,
                    persona.Title,
                    Claims = claims.Count,
                    Regions = string.Join(", ", claims.Select(_ => _.Region).Distinct().Order()),
                    Customers = claims.Select(_ => _.Customer).Distinct().Count(),
                    Notes = await query.ClaimNote.CountAsync(),
                    PrivilegedNotes = await query.ClaimNote.CountAsync(_ => _.Privileged),
                    Documents = await query.ClaimDocument.CountAsync(),
                    Payments = await query.Payment.CountAsync(),
                    Jobs = await query.RepairJob.CountAsync(),
                    Parties = await query.Party.CountAsync(),
                    Policyholders = await query.Policyholder.CountAsync(),
                    Policies = await query.Policy.CountAsync(),
                    Staff = await query.StaffMember.CountAsync(),
                    Suppliers = await query.Supplier.CountAsync(),
                    Delegations = await query.Delegation.CountAsync(),
                    WorkloadLines = await query.RegionWorkload.CountAsync(),

                    // Reference data has no policy: the same for everyone who has signed in.
                    ReferenceRegions = await query.Region.CountAsync(),
                    CoverTypes = await query.CoverType.CountAsync(),
                    Catastrophes = await query.CatastropheEvent.CountAsync()
                });
        }

        await Verify(desks);
    }

    [Test]
    public async Task AnAdjusterSeesOnlyTheirRegion()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");

        var regions = await desk.Query
            .Claim
            .OrderBy(_ => _.Number)
            .Select(_ => new Seen(_.Number, _.Region!.Name, _.Policy!.Policyholder!.Name))
            .Take(200)
            .ToListAsync();

        await Assert.That(regions).IsNotEmpty();
        await Assert.That(regions.All(_ => _.Region == "North")).IsTrue();
    }

    [Test]
    public async Task ACustomerSeesOnlyTheirOwnClaims()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("harriet");

        var claims = await desk.Query
            .Claim
            .OrderBy(_ => _.Number)
            .Select(_ => new Seen(_.Number, _.Region!.Name, _.Policy!.Policyholder!.Name))
            .Take(200)
            .ToListAsync();

        await Assert.That(claims).IsNotEmpty();
        await Assert.That(claims.All(_ => _.Customer == "Harriet Lowe")).IsTrue();
    }

    // begin-snippet: brindleNarrowingTest
    [Test]
    public async Task AClientFilterCanOnlyNarrowWhatThePolicyAllows()
    {
        // Priya asks for the South's claims by name. The policy has already narrowed the query to the
        // North, so the filter she sent has nothing left to match.
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");

        var south = await desk.Query
            .Claim
            .Where(_ => _.Region!.Name == "South")
            .CountAsync();

        await Assert.That(south).IsEqualTo(0);
    }
    // end-snippet

    [Test]
    public async Task ArchivedClaimsAreOffEveryList()
    {
        // The model's own filter, the same for every caller: nobody is being kept from these rows.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var archived = await desk.Query
            .Claim
            .Where(_ => _.Archived)
            .CountAsync();

        await Assert.That(archived).IsEqualTo(0);
    }
}
