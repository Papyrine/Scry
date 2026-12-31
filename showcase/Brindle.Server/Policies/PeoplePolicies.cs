/// <summary>
/// Customers. An adjuster reads the ones with a claim in their region; a supplier, the ones whose
/// claims it is working, since it has to ring them to book the job; a customer, themselves.
/// </summary>
sealed class PolicyholderPolicy :
    CallerPolicy<Policyholder>
{
    protected override IQueryable<Policyholder> ForStaff(IQueryable<Policyholder> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Policies.Any(policy => policy.Claims.Any(claim => claim.RegionId == region)));
    }

    protected override IQueryable<Policyholder> ForSupplier(IQueryable<Policyholder> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.Policies.Any(policy => policy.Claims.Any(claim => claim.Jobs.Any(job => job.SupplierId == supplier))));

    protected override IQueryable<Policyholder> ForPolicyholder(IQueryable<Policyholder> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Id == holder);
}

/// <summary>
/// Policies follow their holder: an adjuster's region, or the customer's own. A repair firm reads the
/// policy of a claim it is working, which is the way from that claim to the customer it has to ring;
/// the sums on it are masked from a firm.
/// </summary>
sealed class PolicyPolicy :
    CallerPolicy<Policy>
{
    protected override IQueryable<Policy> ForStaff(IQueryable<Policy> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.RegionId;
        return source.Where(_ => _.Claims.Any(claim => claim.RegionId == region));
    }

    protected override IQueryable<Policy> ForSupplier(IQueryable<Policy> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.Claims.Any(claim => claim.Jobs.Any(job => job.SupplierId == supplier)));

    protected override IQueryable<Policy> ForPolicyholder(IQueryable<Policy> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.PolicyholderId == holder);
}

/// <summary>
/// Brindle's people. Staff see one another. A customer sees who is handling their claim, and a
/// supplier who sent it the work, which is the adjuster on the claim in both cases.
/// </summary>
sealed class StaffMemberPolicy :
    CallerPolicy<StaffMember>
{
    protected override IQueryable<StaffMember> ForStaff(IQueryable<StaffMember> source, Caller caller, ScryPolicyContext context) =>
        source;

    protected override IQueryable<StaffMember> ForSupplier(IQueryable<StaffMember> source, int supplier, ScryPolicyContext context)
    {
        var claims = context.Db.Set<Claim>().Where(_ => _.Jobs.Any(job => job.SupplierId == supplier));
        return source.Where(_ => claims.Any(claim => claim.AdjusterId == _.Id));
    }

    protected override IQueryable<StaffMember> ForPolicyholder(IQueryable<StaffMember> source, int holder, ScryPolicyContext context)
    {
        var claims = context.Db.Set<Claim>().Where(_ => _.Policy!.PolicyholderId == holder);
        return source.Where(_ => claims.Any(claim => claim.AdjusterId == _.Id));
    }
}

/// <summary>Repair firms. Staff see the panel; a firm sees itself; a customer sees the firms working on their claims.</summary>
sealed class SupplierPolicy :
    CallerPolicy<Supplier>
{
    protected override IQueryable<Supplier> ForStaff(IQueryable<Supplier> source, Caller caller, ScryPolicyContext context) =>
        source;

    protected override IQueryable<Supplier> ForSupplier(IQueryable<Supplier> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => _.Id == supplier);

    protected override IQueryable<Supplier> ForPolicyholder(IQueryable<Supplier> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => _.Jobs.Any(job => job.Claim!.Policy!.PolicyholderId == holder));
}

/// <summary>Who is covering for whom. A supervisor and operations see all of it; anyone else on the staff, their own.</summary>
sealed class DelegationPolicy :
    CallerPolicy<Delegation>
{
    protected override IQueryable<Delegation> ForStaff(IQueryable<Delegation> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.Is(StaffRole.Supervisor) ||
            caller.Is(StaffRole.OpsAdmin))
        {
            return source;
        }

        var member = caller.Id;
        return source.Where(_ => _.StaffMemberId == member);
    }
}

/// <summary>The workload view is management information: an adjuster sees their own region's line, the rest of the staff every line.</summary>
sealed class RegionWorkloadPolicy :
    CallerPolicy<RegionWorkload>
{
    protected override IQueryable<RegionWorkload> ForStaff(IQueryable<RegionWorkload> source, Caller caller, ScryPolicyContext context)
    {
        if (caller.EveryRegion)
        {
            return source;
        }

        var region = caller.Region;
        return source.Where(_ => _.Region == region);
    }
}
