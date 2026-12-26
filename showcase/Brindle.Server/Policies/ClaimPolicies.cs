/// <summary>
/// Which claims a caller may read. An adjuster has their region's; the rest of the staff have all of
/// them; a supplier has the claims it was sent work on; a customer has their own.
/// </summary>
// begin-snippet: brindleClaimPolicy
sealed class ClaimPolicy :
    CallerPolicy<Claim>
{
    protected override IQueryable<Claim> ForStaff(IQueryable<Claim> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.RegionId == region);
    }

    protected override IQueryable<Claim> ForSupplier(IQueryable<Claim> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.Jobs.Any(job => job.SupplierId == supplier));

    protected override IQueryable<Claim> ForPolicyholder(IQueryable<Claim> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Policy!.PolicyholderId == holder);
}
// end-snippet

/// <summary>
/// Notes are the desk's own working file: staff only, and by the claim's region for an adjuster. A
/// note carrying legal advice is read by a supervisor and the fraud team alone.
/// </summary>
sealed class ClaimNotePolicy :
    CallerPolicy<ClaimNote>
{
    protected override IQueryable<ClaimNote> ForStaff(IQueryable<ClaimNote> source, Caller caller, ScryPolicyContext context)
    {
        if (!caller.ReadsPrivileged)
        {
            source = source.Where(_ => !_.Privileged);
        }

        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claim!.RegionId == region);
    }
}

/// <summary>
/// A claim's files. A supplier sees the photos and quotes on the claims it is working; a customer
/// sees what is on their own claims, short of the assessor's report, which is Brindle's.
/// </summary>
sealed class ClaimDocumentPolicy :
    CallerPolicy<ClaimDocument>
{
    protected override IQueryable<ClaimDocument> ForStaff(IQueryable<ClaimDocument> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claim!.RegionId == region);
    }

    protected override IQueryable<ClaimDocument> ForSupplier(IQueryable<ClaimDocument> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ =>
            (_.Kind == DocumentKind.Photo || _.Kind == DocumentKind.Quote) &&
            _.Claim!.Jobs.Any(job => job.SupplierId == supplier));

    protected override IQueryable<ClaimDocument> ForPolicyholder(IQueryable<ClaimDocument> source, int holder, ScryPolicyContext context) =>
        source.Where(_ =>
            _.Kind != DocumentKind.AssessorReport &&
            _.Claim!.Policy!.PolicyholderId == holder);
}

/// <summary>Money against a claim: the staff who can see the claim, and the customer it is paid to.</summary>
sealed class PaymentPolicy :
    CallerPolicy<Payment>
{
    protected override IQueryable<Payment> ForStaff(IQueryable<Payment> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claim!.RegionId == region);
    }

    protected override IQueryable<Payment> ForPolicyholder(IQueryable<Payment> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Claim!.Policy!.PolicyholderId == holder);
}

/// <summary>Repair work: the staff who can see the claim, the firm doing it, and the customer whose home or car it is.</summary>
sealed class RepairJobPolicy :
    CallerPolicy<RepairJob>
{
    protected override IQueryable<RepairJob> ForStaff(IQueryable<RepairJob> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claim!.RegionId == region);
    }

    protected override IQueryable<RepairJob> ForSupplier(IQueryable<RepairJob> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.SupplierId == supplier);

    protected override IQueryable<RepairJob> ForPolicyholder(IQueryable<RepairJob> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Claim!.Policy!.PolicyholderId == holder);
}

/// <summary>
/// The other people in a claim are personal data about someone who is not Brindle's customer, so they
/// are for staff only. Registered on the base, which is what closes the three sources below it too.
/// </summary>
sealed class PartyPolicy :
    CallerPolicy<Party>
{
    protected override IQueryable<Party> ForStaff(IQueryable<Party> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claim!.RegionId == region);
    }
}
