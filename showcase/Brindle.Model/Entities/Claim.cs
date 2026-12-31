namespace Brindle.Model;

public enum ClaimStatus
{
    Lodged,
    Assessing,
    Approved,
    Declined,
    Settled,
    Withdrawn
}

public enum LossType
{
    Storm,
    Fire,
    Theft,
    Collision,
    Water,
    Liability
}

/// <summary>How a claim reached Brindle.</summary>
public enum Channel
{
    /// <summary>Somebody rang the desk. Every claim lodged before the portal took claims.</summary>
    Phone,
    Portal,
    Broker
}

/// <summary>A claim against a policy: the row the whole desk works on.</summary>
[Queryable]
public class Claim
{
    public int Id { get; set; }

    [StringLength(16)]
    public string Number { get; set; } = "";

    public int PolicyId { get; set; }
    public Policy? Policy { get; set; }

    public int RegionId { get; set; }
    public Region? Region { get; set; }

    public int? AdjusterId { get; set; }
    public StaffMember? Adjuster { get; set; }

    public ClaimStatus Status { get; set; }
    public LossType LossType { get; set; }

    public DateOnly LossDate { get; set; }
    public DateTimeOffset LodgedAt { get; set; }

    /// <summary>
    /// How it reached Brindle. Added in the second contract: a column with a default, so a node of
    /// the release before, which has never heard of it, still lodges a claim.
    /// </summary>
    public Channel Channel { get; set; }

    /// <summary>
    /// When the service promise for its current stage runs out, and for a closed claim when its last
    /// one did. Never null, though a closed claim has nothing outstanding: the workboard is paged in
    /// this order, and a page can only be resumed past a row whose place in the order is a value.
    /// </summary>
    public DateTimeOffset DueAt { get; set; }

    [StringLength(200)]
    public string Summary { get; set; } = "";

    /// <summary>
    /// What the customer asked for. Kept from the repair firm sent to quote for the work, which would
    /// otherwise know what to quote.
    /// </summary>
    [Masked]
    public decimal ClaimedAmount { get; set; }

    // begin-snippet: brindleMaskedMembers
    /// <summary>
    /// What Brindle has set aside to pay it. The desk's own figure: a customer who could read it would
    /// know what Brindle expects to settle for.
    /// </summary>
    [Masked]
    public decimal Reserve { get; set; }

    /// <summary>
    /// 0 to 100, from the screening run. High is suspicious. Read by the people who investigate, and
    /// kept from the adjuster as well as the customer: a score that is known changes how a claim is handled.
    /// </summary>
    [Masked]
    public int FraudScore { get; set; }
    // end-snippet

    /// <summary>
    /// Closed long enough ago to be off every list. Hidden by the model's own query filter rather
    /// than by a policy: it is the same for every caller, and nobody is being kept from it.
    /// </summary>
    public bool Archived { get; set; }

    /// <summary>Moves on every write. Never sent to a client: the server uses it to tell two versions of a row apart.</summary>
    [QueryIgnore]
    [Timestamp]
    public byte[] Version { get; set; } = [];

    [QueryableCollection]
    public List<ClaimNote> Notes { get; set; } = [];

    [QueryableCollection]
    public List<ClaimDocument> Documents { get; set; } = [];

    [QueryableCollection]
    public List<Payment> Payments { get; set; } = [];

    [QueryableCollection]
    public List<Party> Parties { get; set; } = [];

    [QueryableCollection]
    public List<RepairJob> Jobs { get; set; } = [];
}
