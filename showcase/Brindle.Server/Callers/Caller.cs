namespace Brindle.Server;

/// <summary>The three kinds of people who sign in to Brindle, and the one who has not.</summary>
public enum CallerKind
{
    Nobody,
    Staff,
    Supplier,
    Policyholder
}

/// <summary>
/// Who is asking. Everything a policy needs to decide what they may read, carried in their sign-in so
/// that deciding it costs no query.
/// </summary>
/// <param name="Id">The key of their row: a staff member's, a supplier's or a policyholder's, by <paramref name="Kind"/>.</param>
/// <param name="Login">What they signed in as, and the name every mailbox and audit record is kept under.</param>
/// <param name="AuthorityLimit">The largest amount a member of staff may approve alone. Zero for anyone else.</param>
public sealed record Caller(
    CallerKind Kind,
    int Id,
    string Login,
    string Name,
    StaffRole? Role = null,
    int? RegionId = null,
    string? Region = null,
    decimal AuthorityLimit = 0)
{
    /// <summary>A request with no sign-in. Every policy answers it with no rows.</summary>
    public static Caller Nobody { get; } = new(CallerKind.Nobody, 0, "", "");

    public bool IsStaff => Kind == CallerKind.Staff;

    public bool Is(StaffRole role) => IsStaff && Role == role;

    /// <summary>
    /// Whether a member of staff works across the whole country. An adjuster handles one region's
    /// claims; a supervisor, the fraud team, finance, the privacy officer and operations do not stop
    /// at a region's edge.
    /// </summary>
    public bool EveryRegion => IsStaff && Role != StaffRole.Adjuster;

    /// <summary>Whether they may read a note carrying legal advice.</summary>
    public bool ReadsPrivileged => Is(StaffRole.Supervisor) || Is(StaffRole.FraudAnalyst);

    /// <summary>
    /// Whether they may read claims that have been archived. The people with a reason to look back:
    /// a supervisor reviewing how a claim was handled, the fraud team looking for a pattern, and the
    /// privacy officer answering someone who asked what Brindle holds about them.
    /// </summary>
    public bool ReadsArchive => Is(StaffRole.Supervisor) || Is(StaffRole.FraudAnalyst) || Is(StaffRole.PrivacyOfficer);
}
