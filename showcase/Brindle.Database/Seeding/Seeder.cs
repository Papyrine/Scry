/// <summary>One run of the seed. Every choice comes from one seeded generator, drawn in a fixed order.</summary>
sealed class Seeder(ClaimsContext context, DateTimeOffset now, SeedSize size)
{
    // Rows saved per round trip. Small enough that a large seed never holds much in the change tracker.
    const int chunk = 1000;

    readonly Random random = new(1729);
    readonly DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);

    readonly List<Region> regions = [];
    readonly List<CoverType> covers = [];
    readonly List<StaffMember> staff = [];
    readonly List<Supplier> suppliers = [];
    readonly List<PolicyRef> policies = [];

    // An active adjuster's key, by region.
    readonly List<List<int>> adjusters = [];

    // Who signs off in each region.
    readonly List<int> supervisors = [];

    int sequence;
    int policyNumber;

    /// <summary>What a claim needs to know about the policy it is against, kept after the policy itself is let go.</summary>
    sealed record PolicyRef(int Id, string Cover, int Region, string Holder, decimal Excess);

    (int Holders, int Claims) Scale =>
        size switch
        {
            SeedSize.Tests => (16, 48),
            SeedSize.Demo => (400, 1_600),
            _ => (40_000, 200_000)
        };

    public async Task Run(Cancel cancel)
    {
        await Reference(cancel);
        await Customers(cancel);
        await Claims(cancel);
        await Delegations(cancel);
    }

    async Task Reference(Cancel cancel)
    {
        regions.AddRange(
        [
            new() {Code = "NTH", Name = "North"},
            new() {Code = "MID", Name = "Midlands"},
            new() {Code = "STH", Name = "South"},
            new() {Code = "WST", Name = "West"}
        ]);
        context.AddRange(regions);

        covers.AddRange(
        [
            // Both of a cover's old members are still filled: the release before reads them, and
            // for as long as it may be running, a row without them is a row it gets wrong.
#pragma warning disable CS0618
            new() {Code = "HOME", Name = "Home buildings", DefaultExcess = 350},
            new() {Code = "CONT", Name = "Home contents", DefaultExcess = 250},
            new() {Code = "MOTR", Name = "Motor comprehensive", DefaultExcess = 500},
            new() {Code = "LAND", Name = "Landlord", DefaultExcess = 400},
            new() {Code = "TRVL", Name = "Travel", DefaultExcess = 100, Retired = true, Availability = Availability.Retired}
#pragma warning restore CS0618
        ]);
        context.AddRange(covers);
        await context.SaveChangesAsync(cancel);

        var north = regions[0].Id;
        var midlands = regions[1].Id;
        var south = regions[2].Id;
        var west = regions[3].Id;

        // The first six are who the persona picker offers. The rest are their colleagues.
        staff.AddRange(
        [
            Member("priya", "Priya Nair", StaffRole.Adjuster, north, 5_000),
            Member("marcus", "Marcus Bell", StaffRole.Supervisor, north, 50_000),
            Member("dana", "Dana Okafor", StaffRole.FraudAnalyst, south, 0),
            Member("felix", "Felix Hartmann", StaffRole.Finance, midlands, 250_000),
            Member("olive", "Olive Brandt", StaffRole.PrivacyOfficer, south, 0),
            Member("sam", "Sam Whitlock", StaffRole.OpsAdmin, midlands, 0),
            Member("jonah", "Jonah Reid", StaffRole.Adjuster, south, 5_000),
            Member("amara", "Amara Diallo", StaffRole.Adjuster, midlands, 5_000),
            Member("leo", "Leo Marsh", StaffRole.Adjuster, west, 5_000),
            Member("nadia", "Nadia Castell", StaffRole.Adjuster, north, 10_000),
            Member("ingrid", "Ingrid Solberg", StaffRole.Supervisor, south, 50_000),
            Member("ruth", "Ruth Ashby", StaffRole.Adjuster, west, 5_000, active: false)
        ]);
        context.AddRange(staff);

        suppliers.AddRange(
        [
            Firm("tomas", "Reyes Roofing", "Roofing", north, preferred: true),
            Firm("calder-glazing", "Calder Glazing", "Glazing", north),
            Firm("larkfield-motors", "Larkfield Motors", "Motor repair", north),
            Firm("harrow-finch", "Harrow & Finch Motor Repairs", "Motor repair", midlands, preferred: true),
            Firm("penrose", "Penrose Restoration", "Restoration", south, preferred: true),
            Firm("orchard-plumbing", "Orchard Plumbing", "Plumbing", south),
            Firm("westbrook", "Westbrook Electrical", "Electrical", west),
            Firm("tideway", "Tideway Builders", "Building", west, preferred: true)
        ]);
        context.AddRange(suppliers);
        await context.SaveChangesAsync(cancel);

        foreach (var region in regions)
        {
            adjusters.Add(
            [
                .. staff
                    .Where(_ => _.Role == StaffRole.Adjuster && _.Active && _.RegionId == region.Id)
                    .Select(_ => _.Id)
            ]);
        }

        var marcus = Staff("marcus");
        var ingrid = Staff("ingrid");
        supervisors.AddRange([marcus, marcus, ingrid, ingrid]);
        context.ChangeTracker.Clear();
    }

    static StaffMember Member(string login, string name, StaffRole role, int region, decimal limit, bool active = true) =>
        new()
        {
            Login = login,
            Name = name,
            Email = $"{login}@brindle.example",
            Role = role,
            RegionId = region,
            AuthorityLimit = limit,
            Active = active
        };

    static Supplier Firm(string login, string name, string trade, int region, bool preferred = false) =>
        new()
        {
            Login = login,
            Name = name,
            Trade = trade,
            RegionId = region,
            Preferred = preferred
        };

    int Staff(string login) => staff.Single(_ => _.Login == login).Id;

    async Task Customers(Cancel cancel)
    {
        var total = Scale.Holders;
        for (var start = 0; start < total; start += chunk)
        {
            var batch = new List<(Policyholder Holder, int Region)>();
            for (var index = start; index < Math.Min(start + chunk, total); index++)
            {
                batch.Add(Holder(index));
            }

            context.AddRange(batch.Select(_ => _.Holder));
            await context.SaveChangesAsync(cancel);

            foreach (var (holder, region) in batch)
            {
                foreach (var policy in holder.Policies)
                {
                    var cover = covers.Single(_ => _.Id == policy.CoverTypeId);
                    policies.Add(new(policy.Id, cover.Code, region, holder.Name, policy.Excess));
                }
            }

            context.ChangeTracker.Clear();
        }
    }

    // The first three are written out, since the stories the app is demonstrated with are theirs.
    (Policyholder Holder, int Region) Holder(int index) =>
        index switch
        {
            0 => (Person("harriet", "Harriet Lowe", region: 0, "HOME", "MOTR"), 0),
            1 => (Person("edwin.marlow", "Edwin Marlow", region: 0, "HOME"), 0),
            2 => (Person("celia.draycott", "Celia Draycott", region: 2, "CONT"), 2),
            _ => Anyone(index)
        };

    (Policyholder Holder, int Region) Anyone(int index)
    {
        var first = Pick(SeedText.FirstNames);
        var surname = Pick(SeedText.Surnames);
        var region = random.Next(regions.Count);
        var login = $"{first}.{surname}.{index}".ToLowerInvariant();
        var count = Chance(0.3) ? 2 : 1;
        var codes = new string[count];
        for (var position = 0; position < count; position++)
        {
            // Travel is no longer sold, so few still hold it.
            codes[position] = Chance(0.04) ? "TRVL" : covers[random.Next(4)].Code;
        }

        return (Person(login, $"{first} {surname}", region, codes), region);
    }

    Policyholder Person(string login, string name, int region, params string[] codes)
    {
        var town = Pick(SeedText.Towns[region]);
        var holder = new Policyholder
        {
            Login = login,
            Name = name,
            DateOfBirth = today.AddDays(-random.Next(21 * 365, 82 * 365)),
            Email = $"{login}@mail.example",
            Phone = $"01632 960{random.Next(1000):000}",
            Address = new()
            {
                Line1 = $"{random.Next(1, 140)} {Pick(SeedText.Streets)}",
                Town = town,
                Postcode = $"{town[..2].ToUpperInvariant()}{random.Next(1, 20)} {random.Next(1, 10)}{Letter()}{Letter()}"
            },
            NationalId = $"QQ{random.Next(1_000_000):000000}{(char)('A' + random.Next(4))}",
            BankAccount = $"GB00BRDL{random.Next(1_000_000):000000}{random.Next(100_000_000):00000000}"
        };

        foreach (var code in codes)
        {
            var cover = covers.Single(_ => _.Code == code);
            var starts = today.AddDays(-random.Next(30, code == "TRVL" ? 900 : 330));
            var ends = starts.AddYears(1);
            holder.Policies.Add(
                new()
                {
                    Number = $"POL-{++policyNumber:0000000}",
                    CoverTypeId = cover.Id,
                    SumInsured = Insured(code),
#pragma warning disable CS0618
                    Excess = cover.DefaultExcess,
#pragma warning restore CS0618
                    StartsOn = starts,
                    EndsOn = ends,
                    Status = ends < today ? PolicyStatus.Lapsed : Chance(0.03) ? PolicyStatus.Cancelled : PolicyStatus.Active
                });
        }

        return holder;
    }

    decimal Insured(string code) =>
        code switch
        {
            "HOME" => Money(250_000, 600_000, 5_000),
            "CONT" => Money(30_000, 90_000, 1_000),
            "MOTR" => Money(8_000, 45_000, 500),
            "LAND" => Money(180_000, 400_000, 5_000),
            _ => Money(2_000, 10_000, 500)
        };

    async Task Claims(Cancel cancel)
    {
        // Oldest first, so that a claim's number and key both follow the order it was lodged in.
        var slots = new List<(double Age, Claim? Written)>();
        foreach (var (age, claim) in Stories())
        {
            slots.Add((age, claim));
        }

        var total = Scale.Claims;
        while (slots.Count < total)
        {
            // Skewed towards the recent: a desk has more of this month's claims than of last year's.
            slots.Add((0.2 + Math.Pow(random.NextDouble(), 2.2) * 420, null));
        }

        slots.Sort((left, right) => right.Age.CompareTo(left.Age));

        for (var start = 0; start < slots.Count; start += chunk)
        {
            var batch = new List<Claim>();
            foreach (var (age, written) in slots.Skip(start).Take(chunk))
            {
                var claim = written ?? Generate(age);
                sequence++;
                claim.Number = $"BR-{claim.LodgedAt.Year}-{sequence:000000}";
                OfficeHours(claim);
                batch.Add(claim);
            }

            context.AddRange(batch);
            await context.SaveChangesAsync(cancel);
            context.ChangeTracker.Clear();
        }
    }

    // Moves each note into the working day it was written on, between nine and five. A moment made
    // from an age alone lands at any hour, and nobody at a desk writes up a file at four in the
    // morning. Never to before the claim was lodged, nor to after the moment the seed is run at.
    void OfficeHours(Claim claim)
    {
        var latest = Moment(0);
        foreach (var note in claim.Notes)
        {
            var written = note.WrittenAt;
            var moved = new DateTimeOffset(written.Year, written.Month, written.Day, 9, 0, 0, TimeSpan.Zero)
                .AddMinutes((int)(written.TimeOfDay.TotalMinutes / 3));
            note.WrittenAt = moved < claim.LodgedAt ? claim.LodgedAt : moved > latest ? latest : moved;
        }
    }

    Claim Generate(double age)
    {
        var policy = Pick(policies);
        var lodged = Moment(age);
        var loss = Pick(SeedText.LossTypes(policy.Cover));
        var status = StatusAt(age);
        var open = status is ClaimStatus.Lodged or ClaimStatus.Assessing or ClaimStatus.Approved;
        var claimed = Claimed(loss);

        int? adjuster = null;
        if (status != ClaimStatus.Lodged || Chance(0.4))
        {
            adjuster = Pick(adjusters[policy.Region]);
        }

        var claim = new Claim
        {
            PolicyId = policy.Id,
            RegionId = regions[policy.Region].Id,
            AdjusterId = adjuster,
            Status = status,
            LossType = loss,
            LossDate = DateOnly.FromDateTime(lodged.UtcDateTime).AddDays(-random.Next(0, 7)),
            LodgedAt = lodged,

            // From the moment and not from the generator: a draw here would move every row after it.
            Channel = (lodged.Minute % 5) switch
            {
                0 => Channel.Broker,
                1 or 2 => Channel.Portal,
                _ => Channel.Phone
            },
            DueAt = open ? Due(lodged, status) : lodged.AddDays(Promise(status)),
            Summary = Pick(SeedText.Summaries(loss)),
            ClaimedAmount = claimed,
            Reserve = status == ClaimStatus.Lodged ? 0 : Rounded(claimed * (decimal)(0.6 + 0.4 * random.NextDouble())),
            FraudScore = (int)(Math.Pow(random.NextDouble(), 3) * 100),
            Archived = !open && age > 180
        };

        if (adjuster is { } author)
        {
            Notes(claim, author, policy.Region, age);
        }

        Documents(claim, age);
        Payments(claim, policy, age);
        Parties(claim);
        Jobs(claim, policy.Region);
        return claim;
    }

    // What a claim's age says about how far it has got.
    ClaimStatus StatusAt(double age)
    {
        var roll = random.NextDouble();
        return age switch
        {
            < 3 => roll < 0.8 ? ClaimStatus.Lodged : ClaimStatus.Assessing,
            < 14 => roll < 0.2 ? ClaimStatus.Lodged : roll < 0.8 ? ClaimStatus.Assessing : ClaimStatus.Approved,
            < 45 => roll < 0.25 ? ClaimStatus.Assessing :
                roll < 0.5 ? ClaimStatus.Approved :
                roll < 0.8 ? ClaimStatus.Settled :
                roll < 0.92 ? ClaimStatus.Declined : ClaimStatus.Withdrawn,
            _ => roll < 0.02 ? ClaimStatus.Assessing :
                roll < 0.72 ? ClaimStatus.Settled :
                roll < 0.9 ? ClaimStatus.Declined : ClaimStatus.Withdrawn
        };
    }

    // When the promise on a claim's current stage runs out. A claim that has been open for months has
    // moved from stage to stage, and each move set a new promise, so its date is near now and not
    // back when it was lodged: a few days late at worst, as a working desk's stragglers are.
    DateTimeOffset Due(DateTimeOffset lodged, ClaimStatus status)
    {
        var due = lodged.AddDays(Promise(status));
        if (due > now.AddDays(-4))
        {
            return due;
        }

        return Moment(4 - 16 * random.NextDouble());
    }

    // The days Brindle promises each stage will take.
    static int Promise(ClaimStatus status) =>
        status switch
        {
            ClaimStatus.Lodged => 10,
            ClaimStatus.Assessing => 21,
            _ => 28
        };

    decimal Claimed(LossType loss) =>
        loss switch
        {
            LossType.Storm => Money(600, 14_000, 50),
            LossType.Fire => Money(2_000, 60_000, 100),
            LossType.Theft => Money(300, 12_000, 50),
            LossType.Collision => Money(400, 9_000, 50),
            LossType.Water => Money(500, 18_000, 50),
            _ => Money(1_000, 30_000, 100)
        };

    void Notes(Claim claim, int author, int region, double age)
    {
        var count = claim.Status == ClaimStatus.Lodged ? random.Next(0, 2) : random.Next(1, 5);
        var times = new List<double>();
        for (var index = 0; index < count; index++)
        {
            times.Add(random.NextDouble());
        }

        times.Sort();
        foreach (var time in times)
        {
            var privileged = Chance(0.06);
            claim.Notes.Add(
                new()
                {
                    AuthorId = privileged ? supervisors[region] : author,
                    WrittenAt = Moment(age - time * Math.Min(age, 30)),
                    Text = privileged ? Pick(SeedText.PrivilegedNotes) : Pick(SeedText.Notes),
                    Privileged = privileged
                });
        }
    }

    void Documents(Claim claim, double age)
    {
        var count = random.Next(0, 4);
        for (var index = 0; index < count; index++)
        {
            var kind = index == 0 ? DocumentKind.Photo : (DocumentKind)random.Next(5);
            claim.Documents.Add(Document(kind, index + 1, Moment(age - random.NextDouble() * Math.Min(age, 10))));
        }
    }

    ClaimDocument Document(DocumentKind kind, int number, DateTimeOffset uploaded)
    {
        var photo = kind == DocumentKind.Photo;
        var name = kind switch
        {
            DocumentKind.Photo => "damage",
            DocumentKind.Quote => "repair-quote",
            DocumentKind.Invoice => "invoice",
            DocumentKind.AssessorReport => "assessor-report",
            _ => "letter"
        };

        // The number drawn was once the file's size. It now picks the file, which has a size of
        // its own, so the seed draws exactly what it always drew.
        var drawn = photo ? random.Next(180_000, 2_400_000) : random.Next(40_000, 600_000);
        var fileName = $"{name}-{number}.{(photo ? "png" : "pdf")}";
        var (content, thumbnail) = photo
            ? SeedFiles.Photo(drawn)
            : (SeedFiles.Paper(Title(kind), fileName), null as byte[]);
        return new()
        {
            FileName = fileName,
            Kind = kind,
            ContentType = photo ? "image/png" : "application/pdf",
            Size = content.Length,
            UploadedAt = uploaded,
            Content = content,
            Thumbnail = thumbnail
        };
    }

    static string Title(DocumentKind kind) =>
        kind switch
        {
            DocumentKind.Quote => "Repair quote",
            DocumentKind.Invoice => "Invoice",
            DocumentKind.AssessorReport => "Assessor's report",
            _ => "Letter"
        };

    void Payments(Claim claim, PolicyRef policy, double age)
    {
        if (claim.Status is not (ClaimStatus.Approved or ClaimStatus.Settled))
        {
            return;
        }

        var amount = Math.Max(50, claim.Reserve - policy.Excess);
        var proposed = Moment(age * 0.6);
        if (claim.Status == ClaimStatus.Approved)
        {
            var approved = Chance(0.5);
            claim.Payments.Add(
                new()
                {
                    Amount = amount,
                    Payee = policy.Holder,
                    Status = approved ? PaymentStatus.Approved : PaymentStatus.Proposed,
                    ApprovedById = approved ? supervisors[policy.Region] : null,
                    ProposedAt = proposed
                });
            return;
        }

        claim.Payments.Add(
            new()
            {
                Amount = amount,
                Payee = policy.Holder,
                Status = PaymentStatus.Issued,
                ApprovedById = supervisors[policy.Region],
                ProposedAt = proposed,
                IssuedAt = Moment(age * 0.4),
                Reference = $"BACS-{random.Next(100_000_000):00000000}"
            });
    }

    void Parties(Claim claim)
    {
        if (claim.LossType == LossType.Collision && Chance(0.7))
        {
            claim.Parties.Add(
                new ThirdParty
                {
                    Name = Name(),
                    Phone = Phone(),
                    Insurer = Pick(SeedText.Insurers),
                    VehicleRegistration = $"{Letter()}{Letter()}{random.Next(10, 75)} {Letter()}{Letter()}{Letter()}"
                });
        }

        if (Chance(0.18))
        {
            claim.Parties.Add(
                new Witness
                {
                    Name = Name(),
                    Phone = Phone(),
                    Statement = Pick(SeedText.Statements)
                });
        }

        if (Chance(0.08))
        {
            claim.Parties.Add(
                new Claimant
                {
                    Name = Name(),
                    Phone = Phone(),
                    Relationship = Pick(SeedText.Relationships)
                });
        }
    }

    void Jobs(Claim claim, int region)
    {
        var working = claim.Status is ClaimStatus.Assessing or ClaimStatus.Approved or ClaimStatus.Settled;
        if (!working ||
            claim.LossType == LossType.Liability ||
            !Chance(0.55))
        {
            return;
        }

        var status = claim.Status switch
        {
            ClaimStatus.Assessing => Chance(0.5) ? JobStatus.Offered : JobStatus.Accepted,
            ClaimStatus.Approved => Chance(0.5) ? JobStatus.Accepted : JobStatus.Booked,
            _ => JobStatus.Completed
        };
        claim.Jobs.Add(
            new()
            {
                SupplierId = Firm(region, claim.LossType),
                Scope = Pick(SeedText.Scopes(claim.LossType)),
                Status = status,
                Quote = Rounded(claim.ClaimedAmount * (decimal)(0.5 + 0.4 * random.NextDouble())),
                VisitOn = status switch
                {
                    JobStatus.Booked => today.AddDays(random.Next(1, 15)),
                    JobStatus.Completed => DateOnly.FromDateTime(claim.LodgedAt.UtcDateTime).AddDays(random.Next(5, 25)),
                    _ => null
                }
            });
    }

    // A firm whose trade is the work, from the claim's own region where it has one: nobody sends a
    // motor repairer to a burst pipe. And always the roofer for a northern storm.
    int Firm(int region, LossType loss)
    {
        if (region == 0 &&
            loss == LossType.Storm)
        {
            return suppliers[0].Id;
        }

        var regionId = regions[region].Id;
        var trades = SeedText.Trades(loss);
        var suited = suppliers.Where(_ => trades.Contains(_.Trade)).ToList();
        var local = suited.Where(_ => _.RegionId == regionId).ToList();
        return Pick(local.Count > 0 ? local : suited).Id;
    }

    // The claims the app is demonstrated with, written out so that they are there at every size.
    List<(double Age, Claim Claim)> Stories()
    {
        var priya = Staff("priya");
        var marcus = Staff("marcus");
        var jonah = Staff("jonah");
        var nadia = Staff("nadia");
        var north = regions[0].Id;
        var south = regions[2].Id;
        var home = policies[0];
        var motor = policies[1];
        var edwin = policies[2];
        var celia = policies[3];

        // Harriet's roof: within Priya's authority, with a job out to Tomas's firm.
        var roof = Story(home.Id, north, priya, ClaimStatus.Assessing, LossType.Storm, 6.2, "Roof tiles lifted in overnight gale", 4_800, 4_200, 4);
        roof.Notes.Add(Note(priya, 6.0, "Called the policyholder; confirmed loss date and circumstances."));
        roof.Notes.Add(Note(priya, 5.1, "Requested two quotes from panel suppliers."));
        roof.Documents.Add(Document(DocumentKind.Photo, 1, Moment(6.1)));
        roof.Documents.Add(Document(DocumentKind.Photo, 2, Moment(6.1)));
        roof.Documents.Add(Document(DocumentKind.Quote, 3, Moment(4.4)));
        roof.Jobs.Add(
            new()
            {
                SupplierId = suppliers[0].Id,
                Scope = "Strip and re-tile rear roof slope",
                Status = JobStatus.Accepted,
                Quote = 3_950
            });

        // Her car, last quarter: settled and paid.
        var car = Story(motor.Id, north, nadia, ClaimStatus.Settled, LossType.Collision, 71.4, "Rear-ended at traffic lights", 2_350, 2_100, 2);
        car.Notes.Add(Note(nadia, 70.9, "Called the policyholder; confirmed loss date and circumstances."));
        car.Parties.Add(
            new ThirdParty
            {
                Name = "Rufus Penhaligon",
                Phone = "01632 960417",
                Insurer = "Kestrel General",
                VehicleRegistration = "KP21 WNV"
            });
        car.Payments.Add(
            new()
            {
                Amount = 1_600,
                Payee = home.Holder,
                Status = PaymentStatus.Issued,
                ApprovedById = marcus,
                ProposedAt = Moment(52),
                IssuedAt = Moment(49),
                Reference = "BACS-40417766"
            });

        // Edwin's kitchen: more than Priya may approve alone, and with counsel's advice on file.
        var kitchen = Story(edwin.Id, north, priya, ClaimStatus.Assessing, LossType.Fire, 9.5, "Kitchen fire from chip pan", 18_500, 16_000, 12);
        kitchen.Notes.Add(Note(priya, 9.1, "Loss adjuster visit booked."));
        kitchen.Notes.Add(Note(marcus, 7.3, "Counsel's view is that the exclusion applies to the outbuilding only.", privileged: true));
        kitchen.Notes.Add(Note(priya, 3.2, "Quote reviewed, within the expected range."));
        kitchen.Documents.Add(Document(DocumentKind.Photo, 1, Moment(9.4)));
        kitchen.Documents.Add(Document(DocumentKind.AssessorReport, 2, Moment(6.0)));
        kitchen.Payments.Add(
            new()
            {
                Amount = 15_650,
                Payee = edwin.Holder,
                Status = PaymentStatus.Proposed,
                ProposedAt = Moment(2.5)
            });

        // Celia's burglary: the one the fraud screen flagged.
        var burglary = Story(celia.Id, south, jonah, ClaimStatus.Assessing, LossType.Theft, 4.3, "Jewellery and laptop stolen while away", 23_900, 12_000, 87);
        burglary.Notes.Add(Note(jonah, 4.0, "Awaiting the police crime reference number."));
        burglary.Notes.Add(Note(jonah, 2.6, "Chased the customer for proof of ownership."));

        // This morning's, with nobody on it yet.
        var pipe = Story(edwin.Id, north, null, ClaimStatus.Lodged, LossType.Water, 0.12, "Burst pipe in loft flooded two bedrooms", 6_200, 0, 9);

        return
        [
            (6.2, roof),
            (71.4, car),
            (9.5, kitchen),
            (4.3, burglary),
            (0.12, pipe)
        ];
    }

    Claim Story(int policy, int region, int? adjuster, ClaimStatus status, LossType loss, double age, string summary, decimal claimed, decimal reserve, int fraudScore)
    {
        var lodged = Moment(age);
        var open = status is ClaimStatus.Lodged or ClaimStatus.Assessing or ClaimStatus.Approved;
        return new()
        {
            PolicyId = policy,
            RegionId = region,
            AdjusterId = adjuster,
            Status = status,
            LossType = loss,
            LossDate = DateOnly.FromDateTime(lodged.UtcDateTime).AddDays(-1),
            LodgedAt = lodged,
            DueAt = lodged.AddDays(Promise(status)),
            Summary = summary,
            ClaimedAmount = claimed,
            Reserve = reserve,
            FraudScore = fraudScore
        };
    }

    ClaimNote Note(int author, double age, string text, bool privileged = false) =>
        new()
        {
            AuthorId = author,
            WrittenAt = Moment(age),
            Text = text,
            Privileged = privileged
        };

    async Task Delegations(Cancel cancel)
    {
        // Priya is covering the West while a colleague is away, and Jonah covered the Midlands in spring.
        context.AddRange(
            new Delegation
            {
                StaffMemberId = Staff("priya"),
                RegionId = regions[3].Id,
                From = today.AddDays(-2),
                Until = today.AddDays(12)
            },
            new Delegation
            {
                StaffMemberId = Staff("jonah"),
                RegionId = regions[1].Id,
                From = today.AddDays(-60),
                Until = today.AddDays(-46)
            });
        await context.SaveChangesAsync(cancel);
        context.ChangeTracker.Clear();
    }

    // A moment that many days before now, to the second.
    DateTimeOffset Moment(double age)
    {
        var moment = now.AddDays(-age);
        return new(moment.Ticks - moment.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    T Pick<T>(IReadOnlyList<T> items) => items[random.Next(items.Count)];

    bool Chance(double probability) => random.NextDouble() < probability;

    decimal Money(int low, int high, int step) => low + random.Next((high - low) / step + 1) * step;

    static decimal Rounded(decimal amount) => Math.Round(amount / 10) * 10;

    char Letter() => (char)('A' + random.Next(26));

    string Name() => $"{Pick(SeedText.FirstNames)} {Pick(SeedText.Surnames)}";

    string Phone() => $"01632 960{random.Next(1000):000}";
}
