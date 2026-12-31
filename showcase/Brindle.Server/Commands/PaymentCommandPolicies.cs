/// <summary>The desk proposes a payment against an open claim.</summary>
sealed class ProposePaymentPolicy :
    ICommandReasons<ProposePayment, Claim>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().WorksClaims() ? null : "Payments are proposed by the claims desk.";

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim takes no payment."
            : null;
}

/// <summary>
/// A payment waiting for approval is approved by someone on the desk whose authority reaches it.
/// </summary>
/// <remarks>
/// The limit is the caller's and the amount is the row's, so the comparison is made in the database,
/// for every payment a list shows: the Approve button on a £15,650 payment is off for an adjuster
/// with £5,000 of authority and on for a supervisor, and each is told why in the same answer.
/// </remarks>
// begin-snippet: brindleApprovePolicy
sealed class ApprovePaymentPolicy :
    ICommandReasons<ApprovePayment, Payment>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().WorksClaims() ? null : "Payments are approved by the claims desk.";

    public Expression<Func<Payment, string?>> RefuseRow(ScryPolicyContext context)
    {
        // Worked out before the expression is written, so each is a value the row cannot have set.
        var limit = context.Caller().AuthorityLimit;
        var over = $"It is over your authority of {Says.Money(limit)}.";
        return _ => _.Status != PaymentStatus.Proposed
            ? "It is no longer waiting for approval."
            : _.Amount > limit
                ? over
                : null;
    }
}
// end-snippet

/// <summary>Finance sends an approved payment to the bank.</summary>
sealed class IssuePaymentPolicy :
    ICommandReasons<IssuePayment, Payment>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().Is(StaffRole.Finance) ? null : "Payments are issued by finance.";

    public Expression<Func<Payment, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == PaymentStatus.Issued
            ? "It has already been issued."
            : _.Status != PaymentStatus.Approved
                ? "It has not been approved."
                : null;
}
