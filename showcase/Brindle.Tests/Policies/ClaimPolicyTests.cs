using Brindle.Model;
using Brindle.Server;
using Microsoft.AspNetCore.Http;
// The generated enums share their names with the model's. This file is on the server's side.
using StaffRole = Brindle.Model.StaffRole;

/// <summary>
/// The claim policy on its own, over rows held in memory: no server, no database. A policy is an
/// expression over the row, so it can be asked directly which rows it lets through.
/// </summary>
public class ClaimPolicyTests
{
    const int north = 1;
    const int south = 3;
    const int reyes = 7;
    const int harriet = 10;

    static readonly List<Claim> claims =
    [
        Make("N-1", north, holder: harriet, supplier: reyes),
        Make("N-2", north, holder: 11),
        Make("S-1", south, holder: 12, supplier: reyes),
        Make("S-2", south, holder: harriet)
    ];

    [Test]
    public async Task AnAdjusterHasTheirRegion() =>
        await Assert.That(Visible(new(CallerKind.Staff, 1, "priya", "Priya", StaffRole.Adjuster, north, "North")))
            .IsEquivalentTo(["N-1", "N-2"]);

    [Test]
    [Arguments(StaffRole.Supervisor)]
    [Arguments(StaffRole.FraudAnalyst)]
    [Arguments(StaffRole.Finance)]
    [Arguments(StaffRole.PrivacyOfficer)]
    [Arguments(StaffRole.OpsAdmin)]
    public async Task TheRestOfTheStaffHaveEveryRegion(StaffRole role) =>
        await Assert.That(Visible(new(CallerKind.Staff, 2, "someone", "Someone", role, north, "North")))
            .IsEquivalentTo(["N-1", "N-2", "S-1", "S-2"]);

    [Test]
    public async Task ASupplierHasTheClaimsItWasSentWorkOn() =>
        await Assert.That(Visible(new(CallerKind.Supplier, reyes, "tomas", "Reyes Roofing")))
            .IsEquivalentTo(["N-1", "S-1"]);

    [Test]
    public async Task ACustomerHasTheirOwn() =>
        await Assert.That(Visible(new(CallerKind.Policyholder, harriet, "harriet", "Harriet Lowe")))
            .IsEquivalentTo(["N-1", "S-2"]);

    [Test]
    public async Task NobodyHasNone() =>
        await Assert.That(Visible(Caller.Nobody)).IsEmpty();

    static List<string> Visible(Caller caller)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor>(
            new HttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    // Written and read back through the sign-in's own claims, so this also holds the
                    // two halves of that to each other.
                    User = caller.Kind == CallerKind.Nobody ? new() : CallerClaims.Write(caller)
                }
            });
        services.AddScoped<CurrentCaller>();
        using var provider = services.BuildServiceProvider();

        // The claim policy never reads the database, so there is none to give it.
        var context = new ScryPolicyContext(provider, null!);
        return
        [
            .. new ClaimPolicy()
                .Filter(claims.AsQueryable(), context)
                .Select(_ => _.Number)
        ];
    }

    static Claim Make(string number, int region, int holder, int? supplier = null)
    {
        var claim = new Claim
        {
            Number = number,
            RegionId = region,
            Policy = new()
            {
                PolicyholderId = holder
            }
        };
        if (supplier is { } firm)
        {
            claim.Jobs.Add(
                new()
                {
                    SupplierId = firm
                });
        }

        return claim;
    }
}
