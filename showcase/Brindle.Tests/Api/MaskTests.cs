using Scry.Linq;

/// <summary>
/// What a caller reads of a row they may read. A row policy has already decided the rows; these are
/// the members of them that are shown to some callers and read as null to the rest.
/// </summary>
public class MaskTests
{
    // ReSharper disable NotAccessedPositionalProperty.Local
    sealed record Numbered(string Number);

    sealed record Scored(string Number, int? FraudScore);
    // ReSharper restore NotAccessedPositionalProperty.Local

    sealed record Account(string Name, string? BankAccount);

    [Test]
    public async Task WhatEachPersonaIsShown()
    {
        // A hidden member reads as null wherever a query reads it, so counting the rows where it is
        // not null counts the rows it is shown on. Each is written beside the rows the caller reads,
        // which is the row policies' doing and not a mask's.
        var app = await SharedApp.Instance;
        var desks = new List<object>();
        foreach (var persona in Brindle.Server.Personas.All)
        {
            var desk = await app.As(persona.Login);
            var query = desk.Query;
            var claims = await query.Claim.CountAsync();
            var customers = await query.Policyholder.CountAsync();
            var staff = await query.StaffMember.CountAsync();
            var policies = await query.Policy.CountAsync();

            desks.Add(
                new
                {
                    persona.Login,
                    persona.Title,
                    ClaimedAmount = Shown(await query.Claim.CountAsync(_ => _.ClaimedAmount != null), claims, "claims"),
                    Reserve = Shown(await query.Claim.CountAsync(_ => _.Reserve != null), claims, "claims"),
                    FraudScore = Shown(await query.Claim.CountAsync(_ => _.FraudScore != null), claims, "claims"),
                    SumInsured = Shown(await query.Policy.CountAsync(_ => _.SumInsured != null), policies, "policies"),
                    Excess = Shown(await query.Policy.CountAsync(_ => _.Excess != null), policies, "policies"),
                    DateOfBirth = Shown(await query.Policyholder.CountAsync(_ => _.DateOfBirth != null), customers, "customers"),
                    BankAccount = Shown(await query.Policyholder.CountAsync(_ => _.BankAccount != null), customers, "customers"),
                    NationalId = Shown(await query.Policyholder.CountAsync(_ => _.NationalId != null), customers, "customers"),
                    AuthorityLimit = Shown(await query.StaffMember.CountAsync(_ => _.AuthorityLimit != null), staff, "staff"),
                    StaffLogin = Shown(await query.StaffMember.CountAsync(_ => _.Login != null), staff, "staff")
                });
        }

        await Verify(desks);
    }

    static string Shown(int shown, int read, string rows) =>
        $"{shown} of {read} {rows}";

    // begin-snippet: brindleMaskedFilter
    [Test]
    public async Task AHiddenValueCannotBeFoundByFilteringOnIt()
    {
        // A repair firm may read the customer whose job it has, and not their bank account. Hiding
        // only the value it is sent would leave the account readable a character at a time: a filter
        // on it, asked once per guess. The filter reads the null too.
        var app = await SharedApp.Instance;
        var firm = await app.As("tomas");
        var finance = await app.As("felix");

        var guessed = await firm.Query.Policyholder.CountAsync(_ => _.BankAccount!.StartsWith("GB"));
        var read = await finance.Query.Policyholder.CountAsync(_ => _.BankAccount!.StartsWith("GB"));

        await Assert.That(await firm.Query.Policyholder.CountAsync()).IsEqualTo(1);
        await Assert.That(guessed).IsEqualTo(0);
        await Assert.That(read).IsGreaterThan(0);
    }
    // end-snippet

    [Test]
    public async Task AHiddenValueCannotBeFoundByOrderingOnIt()
    {
        // An adjuster does not read the fraud score. Ordering by it would rank their claims by it all
        // the same, if the ordering read the column. It reads the null, so the claims fall back to
        // the order of the second key.
        var app = await SharedApp.Instance;
        var adjuster = await app.As("priya");
        var analyst = await app.As("dana");

        var byScore = await adjuster.Query
            .Claim
            .OrderByDescending(_ => _.FraudScore)
            .ThenBy(_ => _.Number)
            .Select(_ => new Numbered(_.Number))
            .Take(200)
            .ToListAsync();
        var byNumber = await adjuster.Query
            .Claim
            .OrderBy(_ => _.Number)
            .Select(_ => new Numbered(_.Number))
            .Take(200)
            .ToListAsync();
        var ranked = await analyst.Query
            .Claim
            .OrderByDescending(_ => _.FraudScore)
            .ThenBy(_ => _.Number)
            .Select(_ => new Scored(_.Number, _.FraudScore))
            .Take(200)
            .ToListAsync();

        await Assert.That(byScore).IsEquivalentTo(byNumber, CollectionOrdering.Matching);

        // And for someone who does read it, the same query is a ranking.
        await Assert.That(ranked.Select(_ => _.FraudScore)).IsInDescendingOrder();
        await Assert.That(ranked.Select(_ => _.FraudScore).Distinct().Count()).IsGreaterThan(1);
    }

    [Test]
    public async Task ASumAddsOnlyWhatTheCallerMayRead()
    {
        var app = await SharedApp.Instance;
        var customer = await app.As("harriet");
        var supervisor = await app.As("marcus");

        var hidden = await customer.Query.Claim.SumAsync(_ => _.Reserve);
        var shown = await supervisor.Query.Claim.SumAsync(_ => _.Reserve);

        await Assert.That(await customer.Query.Claim.CountAsync()).IsGreaterThan(0);
        await Assert.That(hidden ?? 0).IsEqualTo(0);
        await Assert.That(shown ?? 0).IsGreaterThan(0);
    }

    [Test]
    public async Task ACustomerReadsTheirOwnBankAccount()
    {
        var app = await SharedApp.Instance;
        var customer = await app.As("harriet");

        var own = await customer.Query
            .Policyholder
            .OrderBy(_ => _.Id)
            .Select(_ => new Account(_.Name, _.BankAccount))
            .Take(200)
            .ToListAsync();

        await Assert.That(own.Count).IsEqualTo(1);
        await Assert.That(own[0].Name).IsEqualTo("Harriet Lowe");
        await Assert.That(own[0].BankAccount).IsNotNull();
    }

    [Test]
    public async Task ACustomerReadsWhoHandlesTheirClaimAndNotWhatThatPersonSignsInAs()
    {
        // The adjuster on her claim is a row she may read. Their name is shown; their login and how
        // much they may approve are the desk's.
        var app = await SharedApp.Instance;
        var customer = await app.As("harriet");

        var handlers = await customer.Query.StaffMember.CountAsync();
        var logins = await customer.Query.StaffMember.CountAsync(_ => _.Login != null);
        var limits = await customer.Query.StaffMember.CountAsync(_ => _.AuthorityLimit != null);

        await Assert.That(handlers).IsGreaterThan(0);
        await Assert.That(logins).IsEqualTo(0);
        await Assert.That(limits).IsEqualTo(0);
    }
}
