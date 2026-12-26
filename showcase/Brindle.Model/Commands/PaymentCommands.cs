namespace Brindle.Model;

/// <summary>Proposes a payment against a claim, for someone with the authority to approve.</summary>
[Command(typeof(Claim), Result = typeof(PaymentProposed))]
public class ProposePayment
{
    public int ClaimId { get; set; }

    [Range(typeof(decimal), "0.01", "10000000")]
    public decimal Amount { get; set; }

    [StringLength(80, MinimumLength = 2)]
    public string Payee { get; set; } = "";
}

public class PaymentProposed
{
    public int Id { get; set; }
}

/// <summary>Approves a proposed payment, within the approver's own authority.</summary>
// begin-snippet: brindleApprovePayment
[Command(typeof(Payment))]
public class ApprovePayment
{
    public int Id { get; set; }
}
// end-snippet

/// <summary>
/// Sends an approved payment to the bank. The bank takes its time, so the worker does this, and the
/// person who asked is told how it ended wherever they are by then.
/// </summary>
// begin-snippet: brindleIssuePayment
[Command(typeof(Payment))]
public class IssuePayment
{
    public int Id { get; set; }
}
// end-snippet
