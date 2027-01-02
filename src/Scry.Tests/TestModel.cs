using Microsoft.EntityFrameworkCore;

// begin-snippet: previousNamesEnumValue
public enum Status
{
    FullTime,
    PartTime,

    // Renamed from 'Freelancer'; enum value names are sent on the wire as constants, so clients
    // generated before the rename keep resolving.
    [PreviousNames("Freelancer")]
    Contractor
}
// end-snippet

[Queryable]
public class Department
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    // Deliberately not opted in: Employee carries a row policy in some tests, and a collection of a
    // policied type is refused at startup.
    public List<Employee> Employees { get; set; } = [];
}

[Flags]
public enum Perks
{
    None = 0,
    Parking = 1,
    Gym = 2,
    Remote = 4
}

[Queryable]
public class Employee
{
    public int Id { get; set; }

    // begin-snippet: previousNamesMember
    // Renamed from 'FullName'; the previous name still resolves for clients generated before it.
    [PreviousNames("FullName")]
    public string Name { get; set; } = "";
    // end-snippet
    public Status Status { get; set; }

    // A [Flags] member, which is what HasFlag reads. A combined constant travels by name — "Parking,
    // Gym" — exactly as Enum.ToString spells it, and Enum.Parse reads it back.
    public Perks Perks { get; set; }
    public bool Active { get; set; }

    public int? ManagerId { get; set; }
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // begin-snippet: binaryTransferMember
    // Travels as a raw multipart part in HTTP responses instead of base64 in the JSON payload, and —
    // being a photograph of a person — is never written to a cache that outlives the session reading it.
    [BinaryTransfer]
    [Sensitive]
    public byte[] Avatar { get; set; } = [];
    // end-snippet

    // A complex type mapped to a JSON column (see TestContext.OnModelCreating). Traversable via
    // [QueryableComplex]; exercises Scry rebinding member access that EF translates into the JSON column.
    public Address Address { get; set; } = new();

    // begin-snippet: queryableComplexCollection
    // A JSON array of value objects: a complex-type collection mapped into one column. Aggregable and
    // flattenable exactly like a collection of entities — the element type being [QueryableComplex]
    // rather than a source changes nothing about how a client queries it.
    [QueryableCollection]
    public List<Address> PreviousAddresses { get; set; } = [];
    // end-snippet

    // An optional struct complex type: a Nullable<Workstation>, which every reader of a member path
    // unwraps to reach the struct's own members. Alice and Bob have one; the others read as null.
    public Workstation? Workstation { get; set; }

    [QueryIgnore]
    public decimal Salary { get; set; }
}

/// <summary>
/// The temporal types a date is not: an elapsed time, a bare date, a bare time, and an offset one.
/// Each maps to a column of its own on SQL Server, so the functions over them are exercised as
/// translated SQL rather than in memory. Carries a plain binary member for the same reason.
/// </summary>
/// <summary>
/// A base that never opted in. Its members are exposed on the derived type that did, as if declared
/// there: the generator reads a base in the model assembly whether or not it opted in, and the server
/// reads the same members by reflection. Not a source, and never an <c>OfType</c> target.
/// </summary>
public abstract class Audited
{
    public string CreatedBy { get; set; } = "";

    // Overridden below, so the member is declared twice in metadata and once in reflection; both
    // sides have to describe it once.
    public virtual string Notes { get; set; } = "";

    // Marked here and overridden below without the attribute. The generator carries the attributes
    // of every declaration along the chain onto the one member, so the server has to read through
    // the override too — or the override is sensitive to the client and not to the server.
    [Sensitive]
    public virtual string Reviewer { get; set; } = "";

    // The same shape for the hard stop: hidden on the base, overridden below, hidden on both sides.
    [QueryIgnore]
    public virtual string AuditTrail { get; set; } = "";
}

/// <summary>
/// Every shape the generator and the server once described differently, on one type, so
/// <c>LockstepTests</c> catches a divergence in any of them: an unannotated base, an override, an
/// indexer, and collections declared as arrays.
/// </summary>
[Queryable]
public class Invoice :
    Audited
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public override string Notes { get; set; } = "";
    public override string Reviewer { get; set; } = "";
    public override string AuditTrail { get; set; } = "";

    // An indexer is a property with parameters, which no query names and neither side exposes.
    public string this[int index] => Number;

    [QueryableCollection]
    public string[] Tags { get; set; } = [];

    [QueryableCollection]
    public int[] Weights { get; set; } = [];
}

[Queryable]
public class Shift
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    // An elapsed time, whose parts are read in the plural — Hours, not Hour.
    public TimeSpan Duration { get; set; }

    public Date Day { get; set; }
    public Time Start { get; set; }
    public DateTimeOffset Stamped { get; set; }

    // A plain byte[]: neither an attachment nor a binary transfer, so it is an ordinary value a query
    // can ask questions about without ever reading.
    public byte[] Signature { get; set; } = [];
}

/// <summary>
/// Members typed as enums of the base class library. Declared outside the model, so neither side can
/// describe them from it — but every client already has them, so both spell them as the BCL type and
/// neither re-emits them.
/// </summary>
[Queryable]
public class Sitting
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DayOfWeek DayOfWeek { get; set; }
    public DayOfWeek? Recess { get; set; }
    public DateTimeKind Clock { get; set; }

    [QueryableCollection]
    public List<DayOfWeek> Alternates { get; set; } = [];
}

/// <summary>
/// An outbound call, typed with <see cref="System.Net.HttpStatusCode"/>: a BCL enum that lives outside
/// CoreLib, and that names some values twice (Redirect and Found are both 302).
/// </summary>
[Queryable]
public class Callback
{
    public int Id { get; set; }
    public string Url { get; set; } = "";
    public HttpStatusCode Status { get; set; }
    public HttpStatusCode? Retry { get; set; }
}

/// <summary>
/// A contractor's engagement through an agency, whose pay a caller reads only for the agency its
/// <see cref="PayDesk"/> holds: every kind of member masked — a value, a reference, a navigation, a
/// collection of rows and a collection of values — by one policy.
/// </summary>
[Queryable]
public class Engagement
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Agency { get; set; } = "";

    // begin-snippet: maskedMembers
    [Masked<PayPolicy>]
    public decimal Rate { get; set; }

    [Masked<PayPolicy>]
    public string? BankAccount { get; set; }
    // end-snippet

    public int? DepartmentId { get; set; }

    [Masked<PayPolicy>]
    public Department? Department { get; set; }

    [Masked<PayPolicy>]
    [QueryableCollection]
    public List<Timesheet> Timesheets { get; set; } = [];

    [Masked<PayPolicy>]
    [QueryableCollection]
    public List<string> Allowances { get; set; } = [];

    // Masked like the others, unless a host attaches OpenGradePolicy in place of the attribute's.
    [Masked<PayPolicy>]
    public int Grade { get; set; }
}

/// <summary>A week's hours billed against an <see cref="Engagement"/>.</summary>
[Queryable]
public class Timesheet
{
    public int Id { get; set; }
    public int EngagementId { get; set; }
    public decimal Hours { get; set; }
}

/// <summary>
/// The agency whose pay a caller may read, which a test puts in the call's services as an app puts the
/// caller's own grants there: what <see cref="PayPolicy"/> decides from.
/// </summary>
public sealed class PayDesk
{
    public string Agency { get; init; } = "";
}

/// <summary>
/// A notice board, which is archived rather than deleted, and may be private: two filters the model
/// declares by name, so a host can lift the one and keep the other.
/// </summary>
[Queryable]
public class Board
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Archived { get; set; }
    public bool Private { get; set; }

    [QueryableCollection]
    public List<Notice> Notices { get; set; } = [];
}

/// <summary>
/// A notice, soft deleted: the model's unnamed filter hides a deleted one from every query that does
/// not lift it. Its board is optional, so a notice on a board the board's filters hide still reads, with
/// no board.
/// </summary>
[Queryable]
public class Notice
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public bool Deleted { get; set; }
    public int? BoardId { get; set; }
    public Board? Board { get; set; }
}

/// <summary>Brings a deleted notice back, so its row is one the model's filter hides.</summary>
// begin-snippet: restoreCommand
[Command(typeof(Notice), IgnoreQueryFilters = true)]
public class RestoreNotice
{
    public int Id { get; set; }
}
// end-snippet

/// <summary>
/// Whether the caller may read what the model's query filters hide, which a test puts in the call's
/// services as an app puts the caller's own grants there: what <see cref="ArchivistPolicy"/> decides from.
/// </summary>
public sealed class Archivist
{
    public bool Allowed { get; init; }
}

// begin-snippet: queryFilterPolicy
public sealed class ArchivistPolicy :
    IQueryFilterPolicy
{
    public bool Allow(ScryPolicyContext context) =>
        context.Services.GetService<Archivist>()?.Allowed == true;
}
// end-snippet

// begin-snippet: untargetedCapability
[Capability(Policy = typeof(ViewArchivePolicy))]
public class ViewArchive;

public sealed class ViewArchivePolicy :
    ICapabilityPolicy<ViewArchive>
{
    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<Archivist>()?.Allowed == true)
        {
            return null;
        }

        return "Only an archivist may view the archive.";
    }
}
// end-snippet

// begin-snippet: targetedCapability
[Capability(typeof(Board), Policy = typeof(PinPolicy))]
public class Pin;
// end-snippet

// begin-snippet: targetedCapabilityPolicy
public sealed class PinPolicy :
    ICapabilityPolicy<Pin, Board>
{
    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<Archivist>()?.Allowed == true)
        {
            return null;
        }

        return "Only an archivist may pin a board.";
    }

    public Expression<Func<Board, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Archived
            ? "An archived board cannot be pinned."
            : _.Private
                ? "A private board cannot be pinned."
                : null;
}
// end-snippet

// begin-snippet: maskPolicy
public sealed class PayPolicy :
    IMaskPolicy<Engagement>
{
    // A caller with no desk reads no pay at all; one with a desk reads the pay of its own agency's
    // engagements, the agency captured into the expression so it is bound for this call.
    public Expression<Func<Engagement, bool>> Visible(ScryPolicyContext context)
    {
        if (context.Services.GetService<PayDesk>() is not { } desk)
        {
            return _ => false;
        }

        var agency = desk.Agency;
        return _ => _.Agency == agency;
    }
}
// end-snippet

/// <summary>
/// Shows <see cref="Engagement.Grade"/> to every caller, where a host attaches it in place of the
/// attribute's policy.
/// </summary>
public sealed class OpenGradePolicy :
    IMaskPolicy<Engagement>
{
    public Expression<Func<Engagement, bool>> Visible(ScryPolicyContext context) =>
        _ => true;
}

/// <summary>
/// A complex value type mapped to JSON. Opted in with [QueryableComplex]: reachable only by
/// traversing from <see cref="Employee"/> (e.g. Address.City), never as a root source. Zip is hidden.
/// </summary>
// begin-snippet: queryableComplex
[QueryableComplex]
[Sensitive]
public class Address
{
    public string City { get; set; } = "";
    public string Country { get; set; } = "";

    [QueryIgnore]
    public string Zip { get; set; } = "";
}
// end-snippet

/// <summary>
/// A complex type declared as a struct, mapped to JSON and optional on <see cref="Employee"/>. Its
/// extension reaches a person directly, so it is marked: a reader that lost the struct behind the
/// Nullable it travels in would let a constant compared against it into a URL.
/// </summary>
[QueryableComplex]
public struct Workstation
{
    public string Room { get; set; }

    [Sensitive]
    public string Extension { get; set; }

    // Declared after Extension and named before it, so the type's sensitivity line is spelled in a
    // different order by declaration than by name. The generator reads members in the first and the
    // server describes them in the second, and both hash the line whole.
    [Sensitive]
    public string? Badge { get; set; }
}

/// <summary>
/// The root of a TPH hierarchy. Opting the base in exposes its own members; a derived type is only
/// reachable — and its own members only readable — once it is opted in on its own.
/// </summary>
// begin-snippet: queryableHierarchy
[Queryable]
public class Asset
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

[Queryable]
public class Vehicle : Asset
{
    public int Wheels { get; set; }
}

[Queryable]
public class Building : Asset
{
    public int Floors { get; set; }
}
// end-snippet

/// <summary>
/// Owns a collection of <see cref="Machine"/>, whose element type carries no policy while an opted-in
/// subclass of it (<see cref="Press"/>) can be given one. That is the shape a flatten followed by a
/// narrowing has to apply the subclass's policy through. A hierarchy of its own rather than
/// <see cref="Asset"/>'s, whose types other fixtures attach policies to — a collection of a policied
/// element is refused at startup. No policy is attached by default, so the shared processor is
/// unchanged; <c>FlattenNarrowPolicyTests</c> registers what it needs.
/// </summary>
[Queryable]
public class Fleet
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    [QueryableCollection]
    public List<Machine> Machines { get; set; } = [];
}

/// <summary>
/// The root of the fleet's TPH hierarchy. The foreign key is a real member, since a policied element
/// is read through the collection by correlating on it, which a shadow property cannot be.
/// </summary>
[Queryable]
public class Machine
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int FleetId { get; set; }
}

[Queryable]
public class Press : Machine
{
    public int Tonnage { get; set; }
}

/// <summary>
/// A third level under <see cref="Machine"/>, so a narrowing can be applied twice down one chain
/// and each level's policy shown to run exactly once. The big press is one of these.
/// </summary>
[Queryable]
public class HeavyPress : Press
{
    public bool Certified { get; set; }
}

/// <summary>
/// A derived fleet, so a flatten can start from a root carrying two policies — its own and the base's.
/// Holds one light press and nothing else, which keeps the heavy-press expectations elsewhere intact.
/// </summary>
[Queryable]
public class Yard : Fleet
{
    public string Site { get; set; } = "";
}

/// <summary>Never attached by default. Hides nothing; counts how often it was applied.</summary>
public sealed class TalliedPressPolicy :
    IReturnablePolicy<Press>
{
    public static int Applications;

    public IQueryable<Press> Filter(IQueryable<Press> source, ScryPolicyContext context)
    {
        Applications++;
        return source;
    }
}

/// <summary>Never attached by default. Hides nothing; counts how often it was applied.</summary>
public sealed class TalliedHeavyPressPolicy :
    IReturnablePolicy<HeavyPress>
{
    public static int Applications;

    public IQueryable<HeavyPress> Filter(IQueryable<HeavyPress> source, ScryPolicyContext context)
    {
        Applications++;
        return source;
    }
}

/// <summary>Never attached by default. Hides the yard at the depot, so a yard root carries a policy of its own.</summary>
public sealed class StaffedYardsOnlyPolicy :
    IReturnablePolicy<Yard>
{
    public IQueryable<Yard> Filter(IQueryable<Yard> source, ScryPolicyContext context) =>
        source.Where(_ => _.Site != "Unstaffed");
}

/// <summary>Never attached by default. Hides the retired fleet, so the root of a flatten carries a policy.</summary>
public sealed class ActiveFleetsOnlyPolicy :
    IReturnablePolicy<Fleet>
{
    public IQueryable<Fleet> Filter(IQueryable<Fleet> source, ScryPolicyContext context) =>
        source.Where(_ => _.Name != "Retired");
}

/// <summary>Never attached by default. Hides the small press, the one row the light-press policy keeps.</summary>
public sealed class WorkingMachinesOnlyPolicy :
    IReturnablePolicy<Machine>
{
    public IQueryable<Machine> Filter(IQueryable<Machine> source, ScryPolicyContext context) =>
        source.Where(_ => _.Name != "Small press");
}

/// <summary>Never attached by default. Keeps the presses of a hundred tonnes and over.</summary>
public sealed class HeavyPressesOnlyPolicy :
    IReturnablePolicy<Press>
{
    public IQueryable<Press> Filter(IQueryable<Press> source, ScryPolicyContext context) =>
        source.Where(_ => _.Tonnage >= 100);
}

/// <summary>Never attached by default. The inverse, keeping the presses under a hundred tonnes.</summary>
public sealed class LightPressesOnlyPolicy :
    IReturnablePolicy<Press>
{
    public IQueryable<Press> Filter(IQueryable<Press> source, ScryPolicyContext context) =>
        source.Where(_ => _.Tonnage < 100);
}

/// <summary>
/// Derives from <see cref="Asset"/> but is deliberately <i>not</i> opted in, so narrowing to it is
/// rejected and its own members stay unreachable.
/// </summary>
public class Artwork : Asset
{
    public string Medium { get; set; } = "";
}

/// <summary>
/// Exposed only through <see cref="Order.Priorities"/>, a collection of values — nothing else names
/// it. The enum still has to reach the client, since its value names are sent on the wire as constants.
/// </summary>
public enum Priority
{
    // Declared out of value order, with a negative value, which an unsigned reading puts last, and with
    // two members sharing one, declared out of name order. The server and the build-time description
    // both order values by EnumOrder's rule, which ModelDescriptionTests compares. No row holds -1, so
    // no response has to write a value that has two names.
    High = 1,
    Low = 0,
    Urgent = -1,
    Critical = -1
}

[Queryable]
public class Order
{
    public int Id { get; set; }
    public string Region { get; set; } = "";
    public decimal Amount { get; set; }

    // Unsigned members: EF maps uint -> bigint and ulong -> decimal(20,0) on SQL Server. Neither has a
    // dedicated ClrTypeTag; their literals use the String tag and are reconciled server-side.
    public uint Quantity { get; set; }
    public ulong Sku { get; set; }

    // A real DateTime column, so the date functions are exercised as translated SQL rather than in
    // memory. Discount is optional, which is what the coalesce and nullable-aggregate paths need.
    public DateTime Placed { get; set; }
    public decimal? Discount { get; set; }

    // A char member: primitive, so already a scalar on both sides. Present to pin that a char constant
    // survives the wire, where it uses the String tag.
    public char Grade { get; set; }

    // Numeric text, which is what the parsing functions read. Chosen so that numeric order and string
    // order disagree — "8" sorts after "40" as text and before it as a number.
    public string Code { get; set; } = "";

    // Boolean text, which is what BooleanFrom reads.
    public string Audited { get; set; } = "";

    // The column a cached row policy reads to know a row needs deciding again. Server-side machinery
    // rather than query surface, so it is hidden like any other member Scry was not told to expose —
    // which is also what pins that a version column need not be one clients can see.
    [QueryIgnore]
    public long Revision { get; set; }

    // begin-snippet: queryableCollection
    // Opted in: a client can ask how many lines an order has, or what they total, or return the values
    // it names of each line as a list in the row — and nothing deeper than that one list.
    [QueryableCollection]
    public List<OrderLine> Lines { get; set; } = [];
    // end-snippet

    // begin-snippet: queryablePrimitiveCollection
    // EF primitive collections — collections of values, which the provider stores as a JSON column.
    // They opt in like any other collection; what differs is that their elements are values, so a
    // question about them reads the element itself rather than a member of it.
    [QueryableCollection]
    public List<string> Tags { get; set; } = [];

    [QueryableCollection]
    public List<int> Scores { get; set; } = [];
    // end-snippet

    // Priority is reachable from nothing else, so this pins that an enum a collection of values reaches
    // is re-emitted to clients exactly as one a scalar member reaches.
    [QueryableCollection]
    public List<Priority> Priorities { get; set; } = [];

    // Never opted in, so it stays invisible exactly as an un-opted-in collection of rows does.
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// The element type of the one exposed collection. Carries no row policy of its own;
/// <see cref="PoliciedCollectionTests"/> attaches <see cref="BulkLinesOnlyPolicy"/> to it.
/// </summary>
[Queryable]
public class OrderLine
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Price { get; set; }

    // A narrow numeric on a collection element: no Sum or Average overload takes a short, so a fold
    // over it is what the server has to widen.
    public short Units { get; set; }

    public int OrderId { get; set; }
    public Order? Order { get; set; }
}

/// <summary>
/// Was exposed as 'Issue' before the CLR type was renamed. Carries its row policy via the
/// [ReturnableWith] attribute rather than a programmatic AddPolicy, exercising the
/// attribute-discovery branch of Schema.ResolvePolicy.
/// </summary>
[Queryable]
[PreviousNames("Issue")]
[ReturnableWith<OpenTicketsOnlyPolicy>]
public class Ticket
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsOpen { get; set; }

    // A Guid ordering key. Guid defines no relational operator, so a cursor seeking past one has to
    // compare it another way — which ClientRoundTripTests pins by paging through this on a real
    // database.
    public Guid Token { get; set; }
}

// begin-snippet: namedSource
/// <summary>
/// Exposed to clients as 'Region', so the CLR type can be renamed without changing the wire
/// contract. Adopting Name was itself a wire rename — it had been exposed as 'SalesRegion' — so the
/// old name is carried as a previous name. Has no DbSet; it exists to pin the naming behaviour.
/// </summary>
[Queryable(Name = "Region")]
[PreviousNames("SalesRegion")]
public class SalesRegion
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}
// end-snippet

/// <summary>
/// A keyless view opted in with [QueryableView]; introspection must report it with Kind 'View'. Has
/// no DbSet — nothing queries it; it exists to pin the view-classification behaviour.
/// </summary>
[QueryableView]
public class DepartmentHeadcount
{
    public string Department { get; set; } = "";

    // begin-snippet: obsoleteMember
    // Deprecated rather than removed: still queryable, still validated, still executed — clients are
    // only warned, at their next rebuild. [QueryIgnore] is what takes it off the surface for good.
    [Obsolete("Counts open roles too; use the Region rollup.")]
    public int Headcount { get; set; }
    // end-snippet
}

/// <summary>
/// Opted in with [Queryable] but marked EF [Keyless], which the schema treats as a view — the
/// documented equivalent of [QueryableView]. Pins that classification path. Deprecated with no
/// message, which reaches the client as a bare [Obsolete] on both the model and its entry point.
/// </summary>
[Queryable]
[Keyless]
[Obsolete]
public class RegionSummary
{
    public string Region { get; set; } = "";
    public decimal Total { get; set; }
}

[QueryablePoco]
public class Holiday
{
    public string Name { get; set; } = "";
    public Date Date { get; set; }

    public static IEnumerable<Holiday> Seed() =>
    [
        new() { Name = "New Year", Date = new(2026, 1, 1) },
        new() { Name = "Workers Day", Date = new(2026, 5, 1) },
        new() { Name = "Christmas", Date = new(2026, 12, 25) }
    ];
}

/// <summary>
/// A POCO derived from <see cref="Holiday"/>, opted in with no registration of its own: its rows are
/// the base's narrowed by type. The shape a policy on a POCO base is reached through by narrowing,
/// where the retype runs over an in-memory query rather than a discriminator. The shared seed carries
/// none, so nothing else sees it; <c>PocoHierarchyTests</c> registers a seed that does.
/// </summary>
[QueryablePoco]
public class PublicHoliday : Holiday
{
    public string Region { get; set; } = "";

    public static IEnumerable<Holiday> SeedWithPublic() =>
    [
        .. Seed(),
        new PublicHoliday { Name = "Anzac Day", Date = new(2026, 4, 25), Region = "AU" },
        new PublicHoliday { Name = "Unpublished day", Date = new(2026, 6, 1), Region = "AU" }
    ];
}

/// <summary>Never attached by default. Hides the holiday nobody has published yet.</summary>
public sealed class PublishedHolidaysOnlyPolicy :
    IReturnablePolicy<Holiday>
{
    public IQueryable<Holiday> Filter(IQueryable<Holiday> source, ScryPolicyContext context) =>
        source.Where(_ => !_.Name.StartsWith("Unpublished"));
}

/// <summary>
/// A TPH root that carries a row policy, with a derived type that opts in and carries one of its own.
/// This is the shape the inheritance guarantee is about: querying <see cref="Announcement"/> directly
/// must apply the base's policy as well as its own, or opting a subclass in would shed the base's.
/// Nothing else queries these, so the rows stay predictable.
/// </summary>
[Queryable]
[ReturnableWith<PublishedPostsOnlyPolicy>]
public class Post
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Published { get; set; }
}

[Queryable]
[ReturnableWith<PinnedAnnouncementsOnlyPolicy>]
public class Announcement : Post
{
    public bool Pinned { get; set; }
}

/// <summary>
/// Carries an attachment, so it is the fixture for everything that reads one. Kept apart from
/// <see cref="Employee"/> deliberately: that type already carries a [BinaryTransfer] member and a row
/// policy in some tests, and an attachment answers to neither. The check comes from
/// [AttachmentWith] rather than a programmatic registration so every existing ScryProcessor.Create in
/// this assembly keeps starting unchanged.
/// </summary>
// begin-snippet: attachmentMember
[Queryable]
[AttachmentWith<UnsealedContractsPolicy>]
public class Contract
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    // Never read by a query. A client sees a handle and fetches the bytes by this row's key, and the
    // declared content type is what that fetch is served as.
    [Attachment(ContentType = "application/pdf")]
    public byte[]? Document { get; set; }
}
// end-snippet

/// <summary>
/// A derived contract, opted in with no attachment policy of its own: the base's applies to it, as
/// a row policy would. Not in the shared seed — a contract more would move every count of them —
/// so the fixture that fetches through it seeds a database of its own.
/// </summary>
[Queryable]
public class SignedContract : Contract
{
    public string Signer { get; set; } = "";
}

/// <summary>
/// A targeted command on <see cref="Contract"/>, renamed on the wire, whose signer the server fills
/// rather than the client. Its policy refuses, row by row, the contract already sealed and any contract
/// with no name — and every row where a <see cref="CommandGate"/> in the call's services is shut, and
/// for a caller with a <see cref="SealDesk"/>, every contract but the one on it.
/// </summary>
[Command(typeof(Contract), Name = "SealContract", Policy = typeof(SealPolicy))]
public class Seal
{
    public int ContractId { get; set; }

    [CommandIgnore]
    public string SealedBy { get; set; } = "";
}

/// <summary>A switch a test puts in the call's services to deny a command outright.</summary>
public sealed class CommandGate
{
    public bool Open { get; init; } = true;
}

/// <summary>
/// Whether the rota is frozen, and why: a switch a test puts in the call's services, as a host keeps its
/// read-only switch where every call can read it. Counts how often it is read.
/// </summary>
public sealed class RotaFreeze
{
    int reads;

    public string? Reason
    {
        get
        {
            Interlocked.Increment(ref reads);
            return field;
        }
        set;
    }

    public int Reads => Volatile.Read(ref reads);
}

// begin-snippet: readOnlyPolicy
public sealed class RotaFreezePolicy :
    IReadOnlyPolicy
{
    public string? ReadOnly(ScryPolicyContext context) =>
        context.Services.GetService<RotaFreeze>()?.Reason;
}
// end-snippet

/// <summary>Thaws the rota: the one command sent while it is frozen.</summary>
// begin-snippet: whileReadOnly
[Command(WhileReadOnly = true)]
public class ThawRota;
// end-snippet

/// <summary>
/// The one contract a caller may seal, which a test puts in the call's services as an app puts the
/// caller's own grants there: what <see cref="SealPolicy"/> decides its rows from.
/// </summary>
public sealed class SealDesk
{
    public int Contract { get; set; }
}

public sealed class SealPolicy :
    ICommandPolicy<Seal, Contract>
{
    public bool Allow(ScryPolicyContext context) =>
        context.Services.GetService<CommandGate>()?.Open ?? true;

    // A name is what a live test changes to flip a row's capability; the sealed id is a literal, which
    // the server binds as a parameter rather than writing into the statement. A caller with a desk may
    // seal only the contract on it, read from this call's services and captured into the expression, so
    // it is bound for this call rather than for whichever caller asked first.
    public Expression<Func<Contract, bool>> Rows(ScryPolicyContext context)
    {
        if (context.Services.GetService<SealDesk>() is { } desk)
        {
            var only = desk.Contract;
            return _ => _.Id == only && _.Id != UnsealedContractsPolicy.SealedId && _.Name != "";
        }

        return _ => _.Id != UnsealedContractsPolicy.SealedId && _.Name != "";
    }
}

/// <summary>
/// Files the scan of a contract, and its cover sheet where there is one: the command that carries files.
/// The cover's name sorts before the scan's, so its bytes are sent first though it is declared second.
/// </summary>
[Command(typeof(Contract), Policy = typeof(ScanContractPolicy))]
[ScanRule]
public class ScanContract
{
    public int ContractId { get; set; }

    [StringLength(20)]
    public string? Note { get; set; }

    [CommandFile(20_000_000, "application/pdf", "image/*")]
    public ScryFile Scan { get; set; } = null!;

    [CommandFile(100_000)]
    public ScryFile? Cover { get; set; }
}

/// <summary>
/// A rule on the class of a command that carries files, doing what a test has it do. Told by the scan's
/// note, since such a rule is given no services to be told through.
/// </summary>
public sealed class ScanRuleAttribute :
    AsyncValidationAttribute
{
    internal static ConcurrentDictionary<string, Func<ScanContract, Cancel, Task<ValidationResult?>>> ByNote { get; } = new();

    protected override ValidationResult IsValid(object? value, ValidationContext context) =>
        throw new NotSupportedException("Asked without waiting.");

    protected override Task<ValidationResult?> IsValidAsync(object? value, ValidationContext context, Cancel cancel)
    {
        if (value is ScanContract {Note: { } note} scan &&
            ByNote.TryGetValue(note, out var rule))
        {
            return rule(scan, cancel);
        }

        return Task.FromResult(ValidationResult.Success);
    }
}

/// <summary>
/// Refuses at each of the places a command is refused: the caller outright, the sealed contract by its
/// row, and a scan by what is said of it, which is all a policy knows of a file.
/// </summary>
public sealed class ScanContractPolicy :
    ICommandPolicy<ScanContract, Contract>,
    ICommandPayloadPolicy<ScanContract>
{
    public const string Unnumbered = "A scan is named for its contract.";

    public bool Allow(ScryPolicyContext context) =>
        context.Services.GetService<CommandGate>()?.Open ?? true;

    public Expression<Func<Contract, bool>> Rows(ScryPolicyContext context) =>
        _ => _.Id != UnsealedContractsPolicy.SealedId;

    public ValueTask<string?> Refuse(ScanContract command, ScryPolicyContext context, Cancel cancel)
    {
        if (command.Scan.Name == "scan.pdf")
        {
            return ValueTask.FromResult<string?>(Unnumbered);
        }

        return ValueTask.FromResult<string?>(null);
    }
}

/// <summary>A targeted command with no policy, deprecated: its capability reads true on every row.</summary>
[Command(typeof(Shift))]
[Obsolete("Shifts are renamed through the rota.")]
public class RenameShift
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>
/// A targeted command whose policy says why: the caller-wide refusal and the row refusals each carry a
/// reason, so a refused row reads its reason and a send against one is told it. It was once named
/// 'ShutShift', and still answers to that.
/// </summary>
// begin-snippet: renamedCommand
[Command(typeof(Shift), Policy = typeof(CloseShiftPolicy))]
[PreviousNames("ShutShift")]
public class CloseShift
{
    public int Id { get; set; }
}
// end-snippet

// begin-snippet: commandReasons
public sealed partial class CloseShiftPolicy :
    ICommandReasons<CloseShift, Shift>
{
    public const string Shut = "Shifts are closed by the rota today.";
    public const string PastMidnight = "It runs past midnight.";
    public const string Unnamed = "It has no name.";

    public string? Refuse(ScryPolicyContext context)
    {
        if (context.Services.GetService<CommandGate>()?.Open ?? true)
        {
            return null;
        }

        return Shut;
    }

    // One reason a literal, the other a local the policy worked out first: both are values the row
    // cannot have written.
    public Expression<Func<Shift, string?>> RefuseRow(ScryPolicyContext context)
    {
        var unnamed = Unnamed;
        return _ => _.Name == "Late" ? PastMidnight : _.Name == "" ? unnamed : null;
    }

}
// end-snippet

// The same policy decides the payload too, which is asked only once the row is found and allowed: a
// test counts what it is shown.
public sealed partial class CloseShiftPolicy :
    ICommandPayloadPolicy<CloseShift>
{
    public ValueTask<string?> Refuse(CloseShift command, ScryPolicyContext context, Cancel cancel)
    {
        context.Services.GetService<PayloadsSeen>()?.Ids.Enqueue(command.Id);
        return ValueTask.FromResult<string?>(null);
    }
}

/// <summary>
/// A report filled in section by section and submitted for review: what a refusal listing the sections
/// still blank, and one naming the report, are about. Who reviews it is masked.
/// </summary>
[Queryable]
public class Report
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Scope { get; set; }
    public string? CurrentState { get; set; }
    public string? Outlook { get; set; }
    public bool Submitted { get; set; }

    [Masked<ReviewerPolicy>]
    public string? Reviewer { get; set; }

    // Kept from every query, so from every reason too.
    [QueryIgnore]
    public string? Notes { get; set; }
}

/// <summary>Submits a report for review, which its policy refuses with reasons built from the row.</summary>
[Command(typeof(Report), Policy = typeof(SubmitReportPolicy))]
public class SubmitReport
{
    public int Id { get; set; }
}

// begin-snippet: rowBuiltReasons
public sealed class SubmitReportPolicy :
    ICommandReasons<SubmitReport, Report>
{
    public string? Refuse(ScryPolicyContext context) =>
        null;

    public Expression<Func<Report, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Submitted
            ? "'" + _.Title + "' has been submitted already."
            : ScryReasons.List(
                "Complete the following before submitting: ",
                ", ",
                _.Scope == null ? "Scope" : null,
                _.CurrentState == null ? "Current state" : null,
                _.Outlook == null ? "Outlook" : null);
}
// end-snippet

/// <summary>
/// Whether the caller may see who reviews a report, which a test puts in the call's services as an app
/// puts the caller's own grants there: what <see cref="ReviewerPolicy"/> decides from.
/// </summary>
public sealed class ReviewDesk
{
    public bool Allowed { get; set; }
}

public sealed class ReviewerPolicy :
    IMaskPolicy<Report>
{
    public Expression<Func<Report, bool>> Visible(ScryPolicyContext context)
    {
        if (context.Services.GetService<ReviewDesk>()?.Allowed == true)
        {
            return _ => true;
        }

        return _ => false;
    }
}

/// <summary>An untargeted command answering with a result, carrying an enum list and a date.</summary>
// begin-snippet: commandDataAnnotations
[Command(Result = typeof(ShiftCreated), Policy = typeof(CreateShiftPolicy))]
public class CreateShift :
    IValidatableObject
{
    [StringLength(40, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public Date Day { get; set; }
    public List<Perks> Perks { get; set; } = [];

    // Asked once every attribute has passed.
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Perks.Distinct().Count() < Perks.Count)
        {
            yield return new("A perk is listed once.", [nameof(Perks)]);
        }
    }
}
// end-snippet

/// <summary>
/// What a person booking a shift can get wrong that the class's DataAnnotations cannot say: registered
/// by the tests that exercise it.
/// </summary>
// begin-snippet: commandValidator
public sealed class CreateShiftValidator :
    ICommandValidator<CreateShift>
{
    public async ValueTask Validate(CreateShift command, ScryCommandErrors<CreateShift> errors, ScryPolicyContext context, Cancel cancel)
    {
        if (command.Day.DayOfWeek == DayOfWeek.Sunday)
        {
            errors.Add(_ => _.Day, "No shift is worked on a Sunday.");
        }

        for (var index = 0; index < command.Perks.Count; index++)
        {
            if (command.Perks[index] == Perks.None &&
                command.Perks.Count > 1)
            {
                errors.Add(_ => _.Perks, index, "'None' cannot be listed beside other perks.");
            }
        }

        var day = command.Day;
        var full = await EntityFrameworkQueryableExtensions.CountAsync(
            context.Db.Set<Shift>(),
            _ => _.Day == day,
            cancel) >= 3;
        if (full)
        {
            errors.Add("That day already has every shift it can take.");
        }
    }
}
// end-snippet

/// <summary>
/// Decides from the payload alone, reading the database: a shift may not take a name another already
/// has. Implements no other rule, so every caller may send it, and every capability says so.
/// </summary>
// begin-snippet: commandPayloadPolicy
public sealed class CreateShiftPolicy :
    ICommandPayloadPolicy<CreateShift>
{
    public async ValueTask<string?> Refuse(CreateShift command, ScryPolicyContext context, Cancel cancel)
    {
        var name = command.Name;
        var taken = await EntityFrameworkQueryableExtensions.AnyAsync(
            context.Db.Set<Shift>(),
            _ => _.Name == name,
            cancel);
        if (taken)
        {
            return $"A shift is already named '{name}'.";
        }

        return null;
    }
}
// end-snippet

/// <summary>Every payload <see cref="CloseShiftPolicy"/>'s payload rule was asked about, where a test registers one.</summary>
public sealed class PayloadsSeen
{
    public ConcurrentQueue<int> Ids { get; } = new();
}

public class ShiftCreated
{
    public int Id { get; set; }
}

/// <summary>
/// <see cref="Contract"/>'s attachment check: everything but the sealed contract, whose document is
/// refused however the row is reached.
/// </summary>
// begin-snippet: attachmentPolicy
public sealed class UnsealedContractsPolicy :
    IAttachmentPolicy<Contract>
{
    /// <summary>The seeded row this refuses, so a denial is exercised without needing a header.</summary>
    public const int SealedId = 3;

    public bool Authorize(ScryAttachmentContext context) =>
        context.KeyValues is not [SealedId];
}
// end-snippet

// begin-snippet: returnablePolicy
/// <summary>A row policy that scopes <see cref="Employee"/> queries to active rows only.</summary>
public sealed class ActiveOnlyPolicy :
    IReturnablePolicy<Employee>
{
    public IQueryable<Employee> Filter(IQueryable<Employee> source, ScryPolicyContext context) =>
        source.Where(_ => _.Active);
}
// end-snippet

/// <summary>
/// Never attached by default. Registering it proves how a collection whose element type is policied
/// is read — <see cref="Order.Lines"/> is a collection of <see cref="OrderLine"/>.
/// </summary>
public sealed class BulkLinesOnlyPolicy :
    IReturnablePolicy<OrderLine>
{
    public IQueryable<OrderLine> Filter(IQueryable<OrderLine> source, ScryPolicyContext context) =>
        source.Where(_ => _.Quantity > 1);
}

/// <summary>
/// Never attached by default. Registering it proves the startup refusal to policy a complex type,
/// which is a member type with no source for a policy to filter — <see cref="Address"/> is reachable
/// only by traversing into it, or by aggregating <see cref="Employee.PreviousAddresses"/>.
/// </summary>
public sealed class UkAddressesOnlyPolicy :
    IReturnablePolicy<Address>
{
    public IQueryable<Address> Filter(IQueryable<Address> source, ScryPolicyContext context) =>
        source.Where(_ => _.Country == "UK");
}

/// <summary>
/// Never attached by default. Takes a dependency and has no other constructor, so it can only be
/// built from a service provider that registers it — which the startup check has to notice, rather
/// than the first query of its source.
/// </summary>
public sealed class NeedsAClockPolicy(TimeProvider clock) :
    IReturnablePolicy<Order>
{
    public IQueryable<Order> Filter(IQueryable<Order> source, ScryPolicyContext context)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return source.Where(_ => _.Placed <= now);
    }
}

/// <summary>The [ReturnableWith] policy on <see cref="Ticket"/>: scopes queries to open tickets.</summary>
public sealed class OpenTicketsOnlyPolicy :
    IReturnablePolicy<Ticket>
{
    public IQueryable<Ticket> Filter(IQueryable<Ticket> source, ScryPolicyContext context) =>
        source.Where(_ => _.IsOpen);
}

/// <summary>
/// The inverse policy, registered via AddPolicy to prove it overrides <see cref="Ticket"/>'s
/// [ReturnableWith] attribute.
/// </summary>
public sealed class ClosedTicketsOnlyPolicy :
    IReturnablePolicy<Ticket>
{
    public IQueryable<Ticket> Filter(IQueryable<Ticket> source, ScryPolicyContext context) =>
        source.Where(_ => !_.IsOpen);
}

/// <summary>The policy on the TPH root <see cref="Post"/>, inherited by <see cref="Announcement"/>.</summary>
public sealed class PublishedPostsOnlyPolicy :
    IReturnablePolicy<Post>
{
    public IQueryable<Post> Filter(IQueryable<Post> source, ScryPolicyContext context) =>
        source.Where(_ => _.Published);
}

/// <summary><see cref="Announcement"/>'s own policy, which narrows on top of the one it inherits.</summary>
public sealed class PinnedAnnouncementsOnlyPolicy :
    IReturnablePolicy<Announcement>
{
    public IQueryable<Announcement> Filter(IQueryable<Announcement> source, ScryPolicyContext context) =>
        source.Where(_ => _.Pinned);
}

/// <summary>
/// Never attached by default. Registered to prove an AddPolicy replaces the attribute on the type it
/// names without displacing what that type inherits.
/// </summary>
public sealed class AllAnnouncementsPolicy :
    IReturnablePolicy<Announcement>
{
    public IQueryable<Announcement> Filter(IQueryable<Announcement> source, ScryPolicyContext context) =>
        source;
}

/// <summary>
/// Never attached by default. Registered against the TPH root <see cref="Asset"/>, which carries no
/// attribute of its own, to prove a programmatic policy reaches the types deriving from it too. The
/// name it hides is the row the inheritance tests then look for.
/// </summary>
public sealed class VisibleAssetsOnlyPolicy :
    IReturnablePolicy<Asset>
{
    public IQueryable<Asset> Filter(IQueryable<Asset> source, ScryPolicyContext context) =>
        source.Where(_ => _.Name != "Trailer");
}

/// <summary>
/// Never attached by default. Denies the trailer, which is also the row
/// <see cref="VisibleAssetsOnlyPolicy"/> hides — so registering both proves a row already hidden is
/// never one a denial is reported for.
/// </summary>
public sealed class FourWheeledVehiclesOnlyPolicy :
    IReturnablePolicy<Vehicle>
{
    public IQueryable<Vehicle> Filter(IQueryable<Vehicle> source, ScryPolicyContext context) =>
        source.Where(_ => _.Wheels == 4);
}

/// <summary>
/// The inverse: denies the van, which <see cref="VisibleAssetsOnlyPolicy"/> allows. The one row left
/// visible being the one it denies is what makes a denial reportable at all.
/// </summary>
public sealed class TwoWheeledVehiclesOnlyPolicy :
    IReturnablePolicy<Vehicle>
{
    public IQueryable<Vehicle> Filter(IQueryable<Vehicle> source, ScryPolicyContext context) =>
        source.Where(_ => _.Wheels == 2);
}

public sealed class TestContext(DbContextOptions<TestContext> options) :
    DbContext(options)
{
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Fleet> Fleets => Set<Fleet>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Sitting> Sittings => Set<Sitting>();
    public DbSet<Callback> Callbacks => Set<Callback>();
    public DbSet<Engagement> Engagements => Set<Engagement>();
    public DbSet<Timesheet> Timesheets => Set<Timesheet>();
    public DbSet<Board> Boards => Set<Board>();
    public DbSet<Notice> Notices => Set<Notice>();
    public DbSet<Report> Reports => Set<Report>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<decimal>().HavePrecision(18, 2);

    // Map the Address complex type into a JSON column, the scenario complex-type support targets.
    protected override void OnModelCreating(ModelBuilder builder)
    {
        // begin-snippet: complexToJson
        builder.Entity<Employee>()
            .ComplexProperty(_ => _.Address)
            .ToJson();
        // end-snippet

        // begin-snippet: complexCollectionToJson
        builder.Entity<Employee>()
            .ComplexCollection(_ => _.PreviousAddresses)
            .ToJson();
        // end-snippet

        builder.Entity<Employee>()
            .ComplexProperty(_ => _.Workstation)
            .ToJson();

        // The attachment tests fetch by key and the policy refuses one row by id, so the ids are seeded
        // explicitly rather than handed out by the identity column. The key itself stays the convention
        // one — only who assigns its value changes.
        builder.Entity<Contract>()
            .Property(_ => _.Id)
            .ValueGeneratedNever();

        // Table-per-hierarchy: every derived type shares the base table and is told apart by a
        // discriminator, which is what OfType narrows on.
        builder.Entity<Vehicle>();
        builder.Entity<Building>();
        builder.Entity<Artwork>();
        builder.Entity<Announcement>();

        builder.Entity<Press>();
        builder.Entity<HeavyPress>();
        builder.Entity<Yard>();
        builder.Entity<SignedContract>();
        builder.Entity<Fleet>()
            .HasMany(_ => _.Machines)
            .WithOne()
            .HasForeignKey(_ => _.FleetId);

        // begin-snippet: queryFilters
        builder.Entity<Notice>()
            .HasQueryFilter(_ => !_.Deleted);
        builder.Entity<Board>()
            .HasQueryFilter("Archive", _ => !_.Archived)
            .HasQueryFilter("Privacy", _ => !_.Private);
        // end-snippet
    }

    static SqlInstance<TestContext> sqlInstance = null!;
    static SqlDatabase<TestContext> database = null!;

    // Every test in this assembly is read-only against the same seed, so the whole fixture shares a
    // single LocalDB database built once by DatabaseSetup. CreateSeeded hands out a fresh context over
    // that database, which keeps it synchronous and leaves the call sites unchanged.
    public static async Task InitializeAsync()
    {
        sqlInstance = new(_ => new(_.Options));
        database = await sqlInstance.Build();
        Seed(database.Context);
    }

    public static async Task ShutdownAsync()
    {
        await database.DisposeAsync();
        sqlInstance.Dispose();
    }

    public static TestContext CreateSeeded() =>
        database.NewConnectionOwnedDbContext();

    /// <summary>
    /// A database of its own, for a test that needs data the shared seed does not have. The shared one
    /// is read-only by design — writing to it would leak into every other test in the assembly — so
    /// anything that has to insert builds its own and disposes it.
    /// </summary>
    /// <remarks>
    /// Each build copies the template's files and attaches them, and the first login waits for that
    /// attach. Two dozen tests doing it at once on a CI runner's disk ran past the 15 second connect
    /// timeout inside EfLocalDb, so only two builds run at a time; the tests themselves stay parallel.
    /// </remarks>
    public static async Task<SqlDatabase<TestContext>> CreateIsolated(string name)
    {
        await isolatedBuilds.WaitAsync();
        try
        {
            return await sqlInstance.Build(name);
        }
        finally
        {
            isolatedBuilds.Release();
        }
    }

    static SemaphoreSlim isolatedBuilds = new(2);

    static void Seed(TestContext context)
    {
        var engineering = new Department
        {
            Name = "Engineering"
        };
        var sales = new Department
        {
            Name = "Sales"
        };
        context.Departments.AddRange(engineering, sales);

        // PreviousAddresses is the JSON array the complex-collection tests read. Aaron's is deliberately
        // empty, so an aggregate over an empty array is covered the way the South order covers it for
        // an entity collection.
        var alice = new Employee
        {
            Name = "Alice",
            Status = Status.FullTime,
            Perks = Perks.Parking | Perks.Gym,
            Active = true,
            Department = engineering,
            Salary = 200_000,
            Avatar = [0x01, 0x02, 0x03],
            Workstation = new()
            {
                Room = "3.14",
                Extension = "4471"
            },
            Address = new()
            {
                City = "London",
                Country = "UK",
                Zip = "EC1"
            },
            PreviousAddresses =
            [
                new()
                {
                    City = "Berlin",
                    Country = "DE",
                    Zip = "10115"
                },
                new()
                {
                    City = "Paris",
                    Country = "FR",
                    Zip = "75001"
                }
            ]
        };
        context.Employees.Add(alice);
        context.Employees.AddRange(
            new()
            {
                Name = "Aaron",
                Status = Status.FullTime,
                Perks = Perks.Gym,
                Active = true,
                Department = engineering,
                Manager = alice,
                Salary = 150_000,
                Avatar = [0x0A, 0x0B],
                Address = new()
                {
                    City = "London",
                    Country = "UK",
                    Zip = "W1"
                }
            },
            new()
            {
                Name = "Bob",
                Status = Status.PartTime,
                Active = false,
                Department = sales,
                Manager = alice,
                Salary = 90_000,
                Avatar = [0xFF],
                Workstation = new()
                {
                    Room = "1.02",
                    Extension = "4482"
                },
                Address = new()
                {
                    City = "Berlin",
                    Country = "DE",
                    Zip = "10115"
                },
                PreviousAddresses =
                [
                    new()
                    {
                        City = "London",
                        Country = "UK",
                        Zip = "EC2"
                    }
                ]
            },
            new()
            {
                Name = "Carol",
                Status = Status.Contractor,
                Perks = Perks.Remote | Perks.Gym,
                Active = true,
                Department = sales,
                Salary = 120_000,
                Avatar = [],
                Address = new()
                {
                    City = "Paris",
                    Country = "FR",
                    Zip = "75001"
                },
                PreviousAddresses =
                [
                    new()
                    {
                        City = "London",
                        Country = "UK",
                        Zip = "SW1"
                    },
                    new()
                    {
                        City = "Berlin",
                        Country = "DE",
                        Zip = "10117"
                    }
                ]
            });

        context.Orders.AddRange(
            new()
            {
                Region = "North",
                Amount = 100m,
                Revision = 1,
                Quantity = 3,
                Sku = 1000,
                Placed = new(2026, 3, 4, 9, 30, 15),
                Discount = 10m,
                Grade = 'A',
                Code = "40",
                Audited = "true",
                Lines =
                [
                    new()
                    {
                        Sku = "A-1",
                        Quantity = 2,
                        Price = 25m,
                        Units = 12
                    },
                    new()
                    {
                        Sku = "A-2",
                        Quantity = 1,
                        Price = 50m,
                        Units = 30
                    }
                ],
                Tags = ["urgent", "export"],
                Scores = [3, 5],
                Priorities = [Priority.High],
                Notes = ["hidden"]
            },
            // Sku is deliberately above long.MaxValue to prove the value survives the String-tag path
            // (a numeric Int64 tag would overflow).
            new()
            {
                Region = "North",
                Amount = 250m,
                Revision = 2,
                Quantity = 7,
                Sku = ulong.MaxValue,
                Placed = new(2026, 7, 20, 14, 5, 0),
                Discount = null,
                Grade = 'B',
                Code = "8",
                Audited = "false",
                Lines =
                [
                    new()
                    {
                        Sku = "B-1",
                        Quantity = 5,
                        Price = 50m,
                        Units = 7
                    }
                ],
                Tags = ["export"],
                Scores = [8],
                Priorities = [Priority.Low, Priority.High]
            },
            // No lines, tags or scores at all, so an aggregate over an empty collection is covered for
            // both a collection of rows and one of values.
            new()
            {
                Region = "South",
                Amount = 75m,
                Revision = 3,
                Quantity = 1,
                Sku = 3000,
                Placed = new(2025, 12, 31, 23, 59, 59),
                Discount = 5m,
                Grade = 'A',
                Code = "17",
                Audited = "true"
            });

        // Durations and stamps chosen so each part reads as a distinct number, and so the two rows
        // disagree on every one of them.
        context.Shifts.AddRange(
            new()
            {
                Name = "Early",
                Duration = new(7, 30, 15),
                Day = new(2026, 3, 4),
                Start = new(6, 15, 30),
                Stamped = new(2026, 3, 4, 6, 15, 30, TimeSpan.FromHours(2)),
                Signature = [0x0A, 0x0B, 0x0C]
            },
            new()
            {
                Name = "Late",
                Duration = new(9, 45, 50),
                Day = new(2026, 7, 19),
                Start = new(14, 5, 0),
                Stamped = new(2026, 7, 19, 14, 5, 0, TimeSpan.Zero),
                Signature = []
            });

        // One row per day kind, each disagreeing with the others on every member, and one with no
        // recess at all, so a filter on the nullable member has a null to tell apart.
        context.Sittings.AddRange(
            new()
            {
                Name = "Opening",
                DayOfWeek = DayOfWeek.Monday,
                Recess = null,
                Clock = DateTimeKind.Utc,
                Alternates = [DayOfWeek.Wednesday, DayOfWeek.Friday]
            },
            new()
            {
                Name = "Midweek",
                DayOfWeek = DayOfWeek.Thursday,
                Recess = DayOfWeek.Friday,
                Clock = DateTimeKind.Local,
                Alternates = [DayOfWeek.Monday]
            },
            new()
            {
                Name = "Weekend",
                DayOfWeek = DayOfWeek.Saturday,
                Recess = DayOfWeek.Sunday,
                Clock = DateTimeKind.Unspecified,
                Alternates = []
            });

        // A success, a failure that was retried, and a redirect stored under one of 302's two names,
        // so a filter written with the other has to find it.
        context.Callbacks.AddRange(
            new()
            {
                Url = "https://example.com/ok",
                Status = HttpStatusCode.OK,
                Retry = null
            },
            new()
            {
                Url = "https://example.com/busy",
                Status = HttpStatusCode.ServiceUnavailable,
                Retry = HttpStatusCode.OK
            },
            new()
            {
                Url = "https://example.com/moved",
                Status = HttpStatusCode.Found,
                Retry = null
            });

        // Two agencies, so a caller holding one reads half the pay. Linus has no department, no bank
        // account and no timesheets, so a hidden value and an absent one are both seen.
        context.Engagements.AddRange(
            new()
            {
                Name = "Ada",
                Agency = "Acme",
                Rate = 120.50m,
                BankAccount = "111",
                Department = engineering,
                Timesheets =
                [
                    new()
                    {
                        Hours = 8
                    },
                    new()
                    {
                        Hours = 7.5m
                    }
                ],
                Allowances = ["Travel", "Meals"],
                Grade = 3
            },
            new()
            {
                Name = "Grace",
                Agency = "Bolt",
                Rate = 95,
                BankAccount = "222",
                Department = sales,
                Timesheets =
                [
                    new()
                    {
                        Hours = 6
                    }
                ],
                Allowances = ["Phone"],
                Grade = 2
            },
            new()
            {
                Name = "Linus",
                Agency = "Acme",
                Rate = 80,
                BankAccount = null,
                Department = null,
                Timesheets = [],
                Allowances = [],
                Grade = 1
            });

        context.Assets.AddRange(
            new Vehicle
            {
                Name = "Van",
                Wheels = 4
            },
            new Vehicle
            {
                Name = "Trailer",
                Wheels = 2
            },
            new Building
            {
                Name = "Depot",
                Floors = 3
            },
            new Artwork
            {
                Name = "Mural",
                Medium = "Paint"
            });

        // A heavy press, a light one, and a plain machine in the active fleet; one more light press in
        // the retired fleet, which ActiveFleetsOnlyPolicy hides when a test attaches it.
        context.Fleets.AddRange(
            new()
            {
                Name = "Main",
                Machines =
                [
                    new HeavyPress
                    {
                        Name = "Big press",
                        Tonnage = 200,
                        Certified = true
                    },
                    new Press
                    {
                        Name = "Small press",
                        Tonnage = 50
                    },
                    new()
                    {
                        Name = "Drill"
                    }
                ]
            },
            new()
            {
                Name = "Retired",
                Machines =
                [
                    new Press
                    {
                        Name = "Old press",
                        Tonnage = 50
                    }
                ]
            },
            // Two yards, each with one light press, so the heavy-press expectations above hold.
            new Yard
            {
                Name = "Depot",
                Site = "Staffed",
                Machines =
                [
                    new Press
                    {
                        Name = "Depot press",
                        Tonnage = 50
                    }
                ]
            },
            new Yard
            {
                Name = "Annex",
                Site = "Unstaffed",
                Machines =
                [
                    new Press
                    {
                        Name = "Annex press",
                        Tonnage = 50
                    }
                ]
            });

        // Tokens fixed rather than generated, so a snapshot ordered by one holds still.
        context.Tickets.AddRange(
            new()
            {
                Name = "Login bug",
                IsOpen = true,
                Token = new("11111111-1111-1111-1111-111111111111")
            },
            new()
            {
                Name = "Signup crash",
                IsOpen = true,
                Token = new("22222222-2222-2222-2222-222222222222")
            },
            new()
            {
                Name = "Old typo",
                IsOpen = false,
                Token = new("33333333-3333-3333-3333-333333333333")
            });

        // Each announcement fails a different one of the two policies, so which of them ran shows in
        // which rows come back. "Unpublished notice" is the row the base's policy exists to hide.
        context.Posts.AddRange(
            new Post
            {
                Name = "Draft post",
                Published = false
            },
            new Post
            {
                Name = "Live post",
                Published = true
            },
            new Announcement
            {
                Name = "Unpublished notice",
                Published = false,
                Pinned = true
            },
            new Announcement
            {
                Name = "Unpinned notice",
                Published = true,
                Pinned = false
            },
            new Announcement
            {
                Name = "Live notice",
                Published = true,
                Pinned = true
            });

        // Ids are assigned explicitly: the attachment tests fetch by key, and the policy refuses one of
        // them by id, so which row is which cannot be left to the identity column.
        context.Contracts.AddRange(
            new()
            {
                Id = 1,
                Name = "Lease",
                Document = [0x11, 0x22, 0x33]
            },
            // No document at all, which is the null a fetch answers with 204 rather than 404.
            new()
            {
                Id = 2,
                Name = "Draft",
                Document = null
            },
            new()
            {
                Id = UnsealedContractsPolicy.SealedId,
                Name = "Sealed",
                Document = [0x44]
            });

        // One board each filter hides, and one none does, which holds a live notice and a deleted one.
        var lobby = new Board
        {
            Name = "Lobby"
        };
        var attic = new Board
        {
            Name = "Attic",
            Archived = true
        };
        var staff = new Board
        {
            Name = "Staff",
            Private = true
        };
        context.Boards.AddRange(lobby, attic, staff);
        context.Notices.AddRange(
            new()
            {
                Title = "Welcome",
                Board = lobby
            },
            new()
            {
                Title = "Fire drill",
                Board = lobby,
                Deleted = true
            },
            new()
            {
                Title = "Old rota",
                Board = attic
            },
            new()
            {
                Title = "Pay rise",
                Board = staff
            });

        context.SaveChanges();
    }
}
