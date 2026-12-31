namespace Brindle.Model;

/// <summary>
/// One member of staff covering another region for a while, as when a colleague is on leave. It widens
/// what they may read without changing any claim.
/// </summary>
[Queryable]
public class Delegation
{
    public int Id { get; set; }

    public int StaffMemberId { get; set; }
    public StaffMember? StaffMember { get; set; }

    public int RegionId { get; set; }
    public Region? Region { get; set; }

    public DateOnly From { get; set; }
    public DateOnly Until { get; set; }
}
