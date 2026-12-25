/// <summary>
/// The fraud score is read by the people who investigate: a supervisor and the fraud team. It is kept
/// from the adjuster working the claim as well as from everyone outside Brindle.
/// </summary>
sealed class FraudScoreMask :
    CallerMask<Claim>
{
    protected override Expression<Func<Claim, bool>> Visible(Caller caller) =>
        caller.Is(StaffRole.Supervisor) || caller.Is(StaffRole.FraudAnalyst) ? Everywhere : Nowhere;
}

/// <summary>
/// What was claimed: the desk, and the customer who claimed it. A repair firm is sent the claim to
/// quote for the work, and a firm that knew the figure would know what to quote.
/// </summary>
sealed class ClaimedAmountMask :
    CallerMask<Claim>
{
    protected override Expression<Func<Claim, bool>> Visible(Caller caller)
    {
        if (caller.Kind == CallerKind.Policyholder)
        {
            var holder = caller.Id;
            return _ => _.Policy!.PolicyholderId == holder;
        }

        return caller.IsStaff ? Everywhere : Nowhere;
    }
}

/// <summary>
/// The sums on a policy: the desk, and the customer whose policy it is. A repair firm reads the
/// policy of a claim it is working and neither sum on it.
/// </summary>
sealed class PolicySumsMask :
    CallerMask<Policy>
{
    protected override Expression<Func<Policy, bool>> Visible(Caller caller)
    {
        if (caller.Kind == CallerKind.Policyholder)
        {
            var holder = caller.Id;
            return _ => _.PolicyholderId == holder;
        }

        return caller.IsStaff ? Everywhere : Nowhere;
    }
}
