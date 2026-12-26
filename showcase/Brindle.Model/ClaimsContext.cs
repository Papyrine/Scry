namespace Brindle.Model;

/// <summary>Brindle's database. The schema itself is owned by the migrations in Brindle.Database.</summary>
public sealed class ClaimsContext(DbContextOptions<ClaimsContext> options) :
    DbContext(options)
{
    /// <summary>The name of the filter that hides archived claims, for a query allowed to lift it.</summary>
    public const string ArchivedFilter = "Archived";

    public DbSet<Region> Regions => Set<Region>();
    public DbSet<CoverType> CoverTypes => Set<CoverType>();
    public DbSet<StaffMember> Staff => Set<StaffMember>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Policyholder> Policyholders => Set<Policyholder>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<Claim> Claims => Set<Claim>();
    public DbSet<ClaimNote> ClaimNotes => Set<ClaimNote>();
    public DbSet<ClaimDocument> ClaimDocuments => Set<ClaimDocument>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<RepairJob> RepairJobs => Set<RepairJob>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<Delegation> Delegations => Set<Delegation>();
    public DbSet<RegionWorkload> RegionWorkloads => Set<RegionWorkload>();
    public DbSet<SigningKey> SigningKeys => Set<SigningKey>();
    public DbSet<Freeze> Freezes => Set<Freeze>();

    // Instants are DateTimeOffset throughout the model: a DateTime is a wall-clock time with no zone,
    // and the same value would mean a different moment to a client in another one.
    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<decimal>().HavePrecision(18, 2);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Region>().HasIndex(_ => _.Code).IsUnique();
        builder.Entity<CoverType>().HasIndex(_ => _.Code).IsUnique();

        // Reference data is never deleted out from under the rows that name it.
        var staff = builder.Entity<StaffMember>();
        staff.HasIndex(_ => _.Login).IsUnique();
        staff.HasOne(_ => _.Region).WithMany().HasForeignKey(_ => _.RegionId).OnDelete(DeleteBehavior.Restrict);

        var supplier = builder.Entity<Supplier>();
        supplier.HasIndex(_ => _.Login).IsUnique();
        supplier.HasOne(_ => _.Region).WithMany().HasForeignKey(_ => _.RegionId).OnDelete(DeleteBehavior.Restrict);

        var policyholder = builder.Entity<Policyholder>();
        policyholder.HasIndex(_ => _.Login).IsUnique();
        policyholder.HasIndex(_ => _.NationalId);
        policyholder.ComplexProperty(_ => _.Address);

        var policy = builder.Entity<Policy>();
        policy.HasIndex(_ => _.Number).IsUnique();
        policy.HasOne(_ => _.Policyholder).WithMany(_ => _.Policies).HasForeignKey(_ => _.PolicyholderId);
        policy.HasOne(_ => _.CoverType).WithMany().HasForeignKey(_ => _.CoverTypeId).OnDelete(DeleteBehavior.Restrict);

        // A column the release before never writes, so the database fills it in.
        builder.Entity<Claim>().Property(_ => _.Channel).HasDefaultValue(Channel.Phone);
        builder.Entity<CoverType>().Property(_ => _.Availability).HasDefaultValue(Availability.OnSale);

        var claim = builder.Entity<Claim>();
        claim.HasIndex(_ => _.Number).IsUnique();

        // The workboard's order, and the one its keyset pages seek on: what is due soonest, with the
        // key to break ties. A page after the first is a seek to the row the last one ended on.
        // Beside the key, what every reader of the board is asked first: whether the claim is
        // archived, and its stage. The oldest dates belong to closed and archived claims, so
        // without these the top of the board opened every one of them to find it was not wanted.
        claim
            .HasIndex(_ => new {_.DueAt, _.Id})
            .IncludeProperties(_ => new {_.Archived, _.Status});

        // The same order inside one region and one stage, which is an adjuster's board and what the
        // workload view counts.
        claim
            .HasIndex(_ => new {_.RegionId, _.Status, _.DueAt, _.Id})
            .IncludeProperties(_ => _.Archived);

        // An adjuster's own list.
        claim.HasIndex(_ => new {_.AdjusterId, _.Status});

        // History, newest first.
        claim.HasIndex(_ => new {_.LodgedAt, _.Id}).IsDescending();

        // The dashboard's counts and sums over the open claims, for one region or for all of them,
        // answered from the index alone: a third of the claims are open, and a claim's whole row is
        // several times what a figure reads of it.
        claim
            .HasIndex(_ => new {_.Status, _.RegionId})
            .IncludeProperties(_ => new {_.Archived, _.LossType, _.DueAt, _.AdjusterId, _.Reserve, _.ClaimedAmount});

        // What a note, a payment or a document reads of its claim to know whether its caller may
        // see it: whether the claim is archived, and its region. The key again, with those two
        // beside it, so that a join from every payment reads a tenth of the pages.
        claim
            .HasIndex(_ => _.Id)
            .IsUnique()
            .IncludeProperties(_ => new {_.Archived, _.RegionId});

        claim.HasOne(_ => _.Policy).WithMany(_ => _.Claims).HasForeignKey(_ => _.PolicyId);
        claim.HasOne(_ => _.Adjuster).WithMany().HasForeignKey(_ => _.AdjusterId).OnDelete(DeleteBehavior.Restrict);
        claim.HasOne(_ => _.Region).WithMany().HasForeignKey(_ => _.RegionId).OnDelete(DeleteBehavior.Restrict);

        // begin-snippet: brindleArchivedFilter
        // Named, so that a query a supervisor sends can lift this one filter and nothing else.
        claim.HasQueryFilter(ArchivedFilter, _ => !_.Archived);

        // What hangs off a claim is archived with it. Under the same name, so that lifting the filter
        // shows an archived claim whole and not as a claim with nothing on it.
        builder.Entity<ClaimNote>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
        builder.Entity<ClaimDocument>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
        builder.Entity<Payment>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
        builder.Entity<RepairJob>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
        builder.Entity<Party>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
        // end-snippet

        var note = builder.Entity<ClaimNote>();
        note.HasIndex(_ => new {_.ClaimId, _.WrittenAt});

        // The newest notes of every claim, which is the dashboard's feed: read from its newest end
        // until enough are found, in place of sorting every note there is.
        note
            .HasIndex(_ => _.WrittenAt)
            .IncludeProperties(_ => new {_.ClaimId, _.Privileged});
        note.HasOne(_ => _.Claim).WithMany(_ => _.Notes).HasForeignKey(_ => _.ClaimId);
        note.HasOne(_ => _.Author).WithMany().HasForeignKey(_ => _.AuthorId).OnDelete(DeleteBehavior.Restrict);

        var document = builder.Entity<ClaimDocument>();
        document.HasIndex(_ => new {_.ClaimId, _.UploadedAt});
        document.HasOne(_ => _.Claim).WithMany(_ => _.Documents).HasForeignKey(_ => _.ClaimId);

        var payment = builder.Entity<Payment>();
        // A claim's payments in order, with what the dashboard adds up beside them.
        payment
            .HasIndex(_ => new {_.ClaimId, _.ProposedAt})
            .IncludeProperties(_ => new {_.Status, _.Amount});

        // The newest payments of every claim, for the same feed.
        payment
            .HasIndex(_ => _.ProposedAt)
            .IncludeProperties(_ => _.ClaimId);
        payment.HasIndex(_ => _.Status);
        payment.HasOne(_ => _.Claim).WithMany(_ => _.Payments).HasForeignKey(_ => _.ClaimId);
        payment.HasOne(_ => _.ApprovedBy).WithMany().HasForeignKey(_ => _.ApprovedById).OnDelete(DeleteBehavior.Restrict);

        var job = builder.Entity<RepairJob>();

        // The same: VisitOn is the contract's new name for a column that keeps its old one.
        job.Property(_ => _.VisitOn).HasColumnName("BookedFor");
        job.HasIndex(_ => new {_.SupplierId, _.Status});
        job.HasOne(_ => _.Claim).WithMany(_ => _.Jobs).HasForeignKey(_ => _.ClaimId);
        job.HasOne(_ => _.Supplier).WithMany(_ => _.Jobs).HasForeignKey(_ => _.SupplierId).OnDelete(DeleteBehavior.Restrict);

        // One table for the three kinds of party.
        var party = builder.Entity<Party>();
        party.HasOne(_ => _.Claim).WithMany(_ => _.Parties).HasForeignKey(_ => _.ClaimId);
        builder.Entity<Claimant>();
        builder.Entity<ThirdParty>();
        builder.Entity<Witness>();

        var delegation = builder.Entity<Delegation>();
        delegation.HasIndex(_ => new {_.StaffMemberId, _.RegionId});
        delegation.HasOne(_ => _.StaffMember).WithMany().HasForeignKey(_ => _.StaffMemberId);
        delegation.HasOne(_ => _.Region).WithMany().HasForeignKey(_ => _.RegionId).OnDelete(DeleteBehavior.Restrict);

        // One row or none, and the key is given, never generated: a second freeze is a key violation.
        // Renamed in the contract and not here: the table, its key and its columns are as the first
        // release's nodes know them.
        var freeze = builder.Entity<Freeze>();
        freeze.ToTable("DeskFreezes");
        freeze.Property(_ => _.Id).ValueGeneratedNever();

        // A view the migrations create. Keyless: the server reads it and never tracks a row of it.
        builder.Entity<RegionWorkload>()
            .HasNoKey()
            .ToView("RegionWorkload");
    }
}

