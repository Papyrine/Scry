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
