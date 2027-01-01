namespace Brindle.Client;

/// <summary>A claim as its own page opens with it.</summary>
/// <remarks>
/// Three of these can be null for one reason: the caller may not read them. A member a mask hides
/// reads as null, whoever asks for it and however. The page asks for all of it and shows what came back.
/// </remarks>
public sealed record ClaimDetail(
    int Id,
    string Number,
    string Summary,
    LossType LossType,
    DateOnly LossDate,
    ClaimStatus Status,
    DateTimeOffset LodgedAt,
    DateTimeOffset DueAt,
    decimal? ClaimedAmount,
    decimal? Reserve,
    int? FraudScore,
    string Region,
    string? Adjuster,
    bool Archived);

/// <summary>The policy a claim is made against. The two sums are masked from a repair firm.</summary>
public sealed record PolicyDetail(string Number, string Cover, decimal? SumInsured, decimal? Excess);

/// <summary>Whose claim it is. The last two are masked, each from a different set of callers.</summary>
public sealed record CustomerDetail(
    string Name,
    string Email,
    string Phone,
    string Street,
    string Town,
    string Postcode,
    DateOnly? DateOfBirth,
    string? BankAccount);

/// <summary>A customer's government identifier, where the caller is shown it.</summary>
public sealed record CustomerIdentity(string? NationalId);

/// <summary>A line of the desk's working file.</summary>
public sealed record NoteRow(int Id, DateTimeOffset WrittenAt, string? Author, string Text, bool Privileged);

/// <summary>
/// A file on a claim: what it is, a small preview where it is a photo, and a handle to the file
/// itself, which is fetched only if somebody opens it.
/// </summary>
public sealed record DocumentRow(
    int Id,
    string FileName,
    DocumentKind Kind,
    string ContentType,
    long Size,
    DateTimeOffset UploadedAt,
    byte[]? Thumbnail,
    ScryAttachment File);

public sealed record PaymentRow(
    int Id,
    decimal Amount,
    string Payee,
    PaymentStatus Status,
    string? ApprovedBy,
    DateTimeOffset ProposedAt,
    DateTimeOffset? IssuedAt,
    string? Reference,
    bool CanApprove,
    string? WhyNotApprove,
    bool CanIssue,
    string? WhyNotIssue);

/// <summary>
/// What this caller may do to a claim, and where not, why. Each pair is a member of the claim's row,
/// decided by the server for this caller and this claim: the same policy the command itself is held
/// to when it is sent. A page reads it to offer a button, turn one off, and say why.
/// </summary>
public sealed record ClaimActions(
    bool CanAssign,
    string? WhyNotAssign,
    bool CanNote,
    string? WhyNotNote,
    bool CanReserve,
    string? WhyNotReserve,
    bool CanPropose,
    string? WhyNotPropose,
    bool CanWithdraw,
    string? WhyNotWithdraw,
    bool CanReopen,
    string? WhyNotReopen,
    bool CanScreen,
    string? WhyNotScreen);

public sealed record JobRow(int Id, string? Firm, string? Trade, string Scope, JobStatus Status, decimal Quote, DateOnly? VisitOn);

public sealed record ThirdPartyRow(int Id, string Name, string? Phone, string? Insurer, string? VehicleRegistration);

public sealed record WitnessRow(int Id, string Name, string? Phone, string? Statement);

public sealed record ClaimantRow(int Id, string Name, string? Phone, string Relationship);

/// <summary>
/// The parts of a claim's file beyond the claim itself. A caller asks for the ones their screen has
/// room for. Which rows of each they are sent is the server's decision, and asking for a part is no
/// way to be sent one: a customer who asks for the notes is answered with none.
/// </summary>
[Flags]
public enum ClaimParts
{
    None = 0,
    Notes = 1,
    Documents = 2,
    Payments = 4,
    Jobs = 8,
    People = 16,
    Identity = 32,
    All = Notes | Documents | Payments | Jobs | People | Identity
}

/// <summary>Everything a claim's page shows.</summary>
/// <param name="Identity">Apart from the rest of the customer because it is asked for apart from them.</param>
public sealed record ClaimFile(
    ClaimDetail Claim,
    ClaimActions? Actions,
    PolicyDetail? Policy,
    CustomerDetail? Customer,
    CustomerIdentity? Identity,
    IReadOnlyList<NoteRow> Notes,
    IReadOnlyList<DocumentRow> Documents,
    IReadOnlyList<PaymentRow> Payments,
    IReadOnlyList<JobRow> Jobs,
    IReadOnlyList<ThirdPartyRow> ThirdParties,
    IReadOnlyList<WitnessRow> Witnesses,
    IReadOnlyList<ClaimantRow> Claimants);

/// <summary>The queries a claim's page makes, and the requests that carry them.</summary>
public static class ClaimFileQueries
{
    // More than any claim in the seed has of anything, and within the server's page limit.
    const int most = 100;

    public static IQueryable<ClaimDetail> ClaimById(this ScryQuery query, int id) =>
        query
            .Claim
            .Where(_ => _.Id == id)
            .Select(_ => new ClaimDetail(
                _.Id,
                _.Number,
                _.Summary,
                _.LossType,
                _.LossDate,
                _.Status,
                _.LodgedAt,
                _.DueAt,
                _.ClaimedAmount,
                _.Reserve,
                _.FraudScore,
                _.Region!.Name,
                _.Adjuster!.Name,
                _.Archived));

    // begin-snippet: brindleClaimActions
    public static IQueryable<ClaimActions> ActionsOn(this ScryQuery query, int id) =>
        query
            .Claim
            .Where(_ => _.Id == id)
            .Select(_ => new ClaimActions(
                _.CanAssignClaim,
                _.WhyNotAssignClaim,
                _.CanAddNote,
                _.WhyNotAddNote,
                _.CanSetReserve,
                _.WhyNotSetReserve,
                _.CanProposePayment,
                _.WhyNotProposePayment,
                _.CanWithdrawClaim,
                _.WhyNotWithdrawClaim,
                _.CanReopenClaim,
                _.WhyNotReopenClaim,
                _.CanScreenClaim,
                _.WhyNotScreenClaim));
    // end-snippet

    // The policy and the customer are asked of their own sources, and found by the claim. Reading
    // them off the claim instead, as _.Policy.Policyholder.Name and a dozen more like it, is one
    // query and reads well, and costs more than it looks: a navigation into a source with a row
    // policy is read through that policy, once for every member read through it. Asked this way,
    // each source's policy runs once.
    // begin-snippet: brindleRootedQueries
    public static IQueryable<PolicyDetail> PolicyOf(this ScryQuery query, int claim) =>
        query
            .Policy
            .Where(_ => _.Claims.Any(made => made.Id == claim))
            .Select(_ => new PolicyDetail(_.Number, _.CoverType!.Name, _.SumInsured, _.Excess));

    public static IQueryable<CustomerDetail> CustomerOf(this ScryQuery query, int claim) =>
        query
            .Policyholder
            .Join(
                query.Policy.Where(_ => _.Claims.Any(made => made.Id == claim)),
                _ => _.Id,
                _ => _.PolicyholderId,
                (holder, policy) => new CustomerDetail(
                    holder.Name,
                    holder.Email,
                    holder.Phone,
                    holder.Address!.Line1,
                    holder.Address!.Town,
                    holder.Address!.Postcode,
                    holder.DateOfBirth,
                    holder.BankAccount));
    // end-snippet

    /// <summary>
    /// The government identifier of whoever made the claim. The model marks it <c>[Sensitive]</c>,
    /// so an answer with it in is one no cache may keep, and a batch is kept or not as a whole.
    /// </summary>
    // begin-snippet: brindleIdentityOf
    public static IQueryable<CustomerIdentity> IdentityOf(this ScryQuery query, int claim) =>
        query
            .Policy
            .Where(_ => _.Claims.Any(made => made.Id == claim))
            .Select(_ => new CustomerIdentity(_.Policyholder!.NationalId));
    // end-snippet

    /// <summary>The newest first, as a file is read.</summary>
    public static IQueryable<NoteRow> NotesOn(this ScryQuery query, int claim) =>
        query
            .ClaimNote
            .Where(_ => _.ClaimId == claim)
            .OrderByDescending(_ => _.WrittenAt)
            .ThenByDescending(_ => _.Id)
            .Select(_ => new NoteRow(_.Id, _.WrittenAt, _.Author!.Name, _.Text, _.Privileged));

    public static IQueryable<DocumentRow> DocumentsOn(this ScryQuery query, int claim) =>
        query
            .ClaimDocument
            .Where(_ => _.ClaimId == claim)
            .OrderBy(_ => _.UploadedAt)
            .ThenBy(_ => _.Id)
            .Select(_ => new DocumentRow(_.Id, _.FileName, _.Kind, _.ContentType, _.Size, _.UploadedAt, _.Thumbnail, _.Content));

    public static IQueryable<PaymentRow> PaymentsOn(this ScryQuery query, int claim) =>
        query
            .Payment
            .Where(_ => _.ClaimId == claim)
            .OrderByDescending(_ => _.ProposedAt)
            .ThenByDescending(_ => _.Id)
            .Select(_ => new PaymentRow(
                _.Id,
                _.Amount,
                _.Payee,
                _.Status,
                _.ApprovedBy!.Name,
                _.ProposedAt,
                _.IssuedAt,
                _.Reference,
                _.CanApprovePayment,
                _.WhyNotApprovePayment,
                _.CanIssuePayment,
                _.WhyNotIssuePayment));

    public static IQueryable<JobRow> JobsOn(this ScryQuery query, int claim) =>
        query
            .RepairJob
            .Where(_ => _.ClaimId == claim)
            .OrderBy(_ => _.Id)
            .Select(_ => new JobRow(_.Id, _.Supplier!.Name, _.Supplier!.Trade, _.Scope, _.Status, _.Quote, _.VisitOn));

    // The other people in a claim are one table of three kinds. Each kind is a source of its own, so
    // narrowing to it is what makes its own members there to be named.
    // begin-snippet: brindleOfType
    public static IQueryable<ThirdPartyRow> ThirdPartiesOn(this ScryQuery query, int claim) =>
        query
            .Party
            .Where(_ => _.ClaimId == claim)
            .OfType<ThirdPartyQueryModel>()
            .OrderBy(_ => _.Id)
            .Select(_ => new ThirdPartyRow(_.Id, _.Name, _.Phone, _.Insurer, _.VehicleRegistration));
    // end-snippet

    public static IQueryable<WitnessRow> WitnessesOn(this ScryQuery query, int claim) =>
        query
            .Party
            .Where(_ => _.ClaimId == claim)
            .OfType<WitnessQueryModel>()
            .OrderBy(_ => _.Id)
            .Select(_ => new WitnessRow(_.Id, _.Name, _.Phone, _.Statement));

    public static IQueryable<ClaimantRow> ClaimantsOn(this ScryQuery query, int claim) =>
        query
            .Party
            .Where(_ => _.ClaimId == claim)
            .OfType<ClaimantQueryModel>()
            .OrderBy(_ => _.Id)
            .Select(_ => new ClaimantRow(_.Id, _.Name, _.Phone, _.Relationship));

    /// <summary>
    /// A claim and the parts of its file asked for, in one round trip. Null where there is no such
    /// claim, or none this caller may read: the two are one answer, and are meant to be.
    /// </summary>
    /// <remarks>
    /// One request carries all of it but the national identifier, which goes in one of its own at the
    /// same time. In the batch it would keep the whole file out of the browser's cache, and a claim
    /// opened again would be sent again in full to everyone, shown that one value or not.
    /// </remarks>
    /// <param name="archive">
    /// Whether to read past the filter that hides archived claims. For a caller with
    /// <c>ReadArchive</c>: the server refuses the whole request from anyone else.
    /// </param>
    // begin-snippet: brindleClaimFile
    public static async Task<ClaimFile?> ReadClaimFile(
        this ScryClient client,
        ScryQuery query,
        int id,
        ClaimParts parts,
        bool archive = false,
        Cancel cancel = default)
    {
        // The one value no cache may keep, asked for by itself so that the rest of the file can be.
        var identity = Identity();

        // One batch, in which each query says which part of the page it is for.
        var asking = new Asking(client);

        // Each terminal hands back a task and sends nothing. The batch is the request, and every
        // task completes when it comes back.
        var claim = asking.For("The claim", Past(query.ClaimById(id))).SingleOrDefaultAsync(cancel);
        var actions = asking.For("Actions", Past(query.ActionsOn(id))).SingleOrDefaultAsync(cancel);
        var policy = asking.For("Customer and policy", Past(query.PolicyOf(id))).SingleOrDefaultAsync(cancel);
        var customer = asking.For("Customer and policy", Past(query.CustomerOf(id))).SingleOrDefaultAsync(cancel);
        var notes = Asked(ClaimParts.Notes, "Notes", query.NotesOn(id));
        var documents = Asked(ClaimParts.Documents, "Documents", query.DocumentsOn(id));
        var payments = Asked(ClaimParts.Payments, "Payments", query.PaymentsOn(id));
        var jobs = Asked(ClaimParts.Jobs, "Repair work", query.JobsOn(id));
        var thirdParties = Asked(ClaimParts.People, "Other people", query.ThirdPartiesOn(id));
        var witnesses = Asked(ClaimParts.People, "Other people", query.WitnessesOn(id));
        var claimants = Asked(ClaimParts.People, "Other people", query.ClaimantsOn(id));

        await Task.WhenAll(identity, asking.SendAsync(cancel));

        if (await claim is not { } detail)
        {
            return null;
        }

        return new(
            detail,
            await actions,
            await policy,
            await customer,
            await identity,
            await notes,
            await documents,
            await payments,
            await jobs,
            await thirdParties,
            await witnesses,
            await claimants);

        // A part nobody asked for is not in the batch at all, and reads as empty.
        async Task<IReadOnlyList<T>> Asked<T>(ClaimParts part, string name, IQueryable<T> rows)
        {
            if (!parts.HasFlag(part))
            {
                return [];
            }

            return await asking.For(name, Past(rows).Take(most)).ToListAsync(cancel);
        }

        async Task<CustomerIdentity?> Identity()
        {
            if (!parts.HasFlag(ClaimParts.Identity))
            {
                return null;
            }

            using (Purpose.Of("Customer and policy"))
            {
                return await Past(query.IdentityOf(id)).SingleOrDefaultAsync(cancel);
            }
        }

        // An archived claim's notes, payments and the rest are hidden by the same filter as the
        // claim, so the whole file is read past it or none is.
        IQueryable<T> Past<T>(IQueryable<T> rows) =>
            archive ? rows.IgnoreQueryFilters() : rows;
    }
    // end-snippet
}
