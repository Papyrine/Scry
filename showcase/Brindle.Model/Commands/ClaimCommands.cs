namespace Brindle.Model;

/// <summary>
/// Opens a claim against a policy. Sent by whoever takes the call: the form's fields are this
/// class's properties, and an error names the one it is about.
/// </summary>
// begin-snippet: brindleLodgeClaim
[Command(Result = typeof(ClaimLodged))]
public class LodgeClaim
{
    [StringLength(16, MinimumLength = 1)]
    public string PolicyNumber { get; set; } = "";

    /// <summary>Where it happened, which is the desk that will work it.</summary>
    public int RegionId { get; set; }

    public LossType LossType { get; set; }

    public DateOnly LossDate { get; set; }

    [StringLength(200, MinimumLength = 10)]
    public string Summary { get; set; } = "";

    /// <summary>What was lost or damaged, a line each.</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>What each line is claimed at, in the order of <see cref="Items"/>.</summary>
    public List<decimal> Amounts { get; set; } = [];
}

public class ClaimLodged
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
}
// end-snippet

/// <summary>Gives a claim to an adjuster, or to another one.</summary>
[Command(typeof(Claim))]
public class AssignClaim
{
    public int Id { get; set; }
    public int AdjusterId { get; set; }
}

/// <summary>
/// Writes a note on a claim's file. Still taken during the month-end freeze: the desk goes on
/// answering the phone while the books are closed.
/// </summary>
// begin-snippet: brindleAddNote
[Command(typeof(Claim), WhileReadOnly = true)]
public class AddNote
{
    public int ClaimId { get; set; }

    [StringLength(2000, MinimumLength = 1)]
    public string Text { get; set; } = "";

    /// <summary>Legal advice, which only some of the desk may read, and so only they may write.</summary>
    public bool Privileged { get; set; }
}
// end-snippet

/// <summary>Sets what Brindle has put aside to pay a claim.</summary>
[Command(typeof(Claim))]
public class SetReserve
{
    public int ClaimId { get; set; }

    [Range(typeof(decimal), "0", "10000000")]
    public decimal Amount { get; set; }
}

/// <summary>Takes a claim off the desk at the customer's request.</summary>
[Command(typeof(Claim))]
public class WithdrawClaim
{
    public int Id { get; set; }

    [StringLength(200, MinimumLength = 5)]
    public string Reason { get; set; } = "";
}

/// <summary>
/// Puts a closed claim back on the desk. An archived claim is hidden from every query by the
/// model's filter, so this finds its row past that filter.
/// </summary>
// begin-snippet: brindleReopenClaim
[Command(typeof(Claim), IgnoreQueryFilters = true)]
public class ReopenClaim
{
    public int Id { get; set; }
}
// end-snippet

/// <summary>
/// Runs the fraud screening over a claim again. Slow, and done by the worker: the server hands it
/// on and the outcome follows.
/// </summary>
[Command(typeof(Claim))]
public class ScreenClaim
{
    public int Id { get; set; }
}

/// <summary>
/// Moves every open claim from one adjuster to another, for leave or a departure. Done by the
/// worker, which answers with how many it moved.
/// </summary>
[Command(Result = typeof(ClaimsReassigned))]
public class ReassignClaims
{
    public int FromAdjusterId { get; set; }
    public int ToAdjusterId { get; set; }
}

public class ClaimsReassigned
{
    public int Count { get; set; }
}
