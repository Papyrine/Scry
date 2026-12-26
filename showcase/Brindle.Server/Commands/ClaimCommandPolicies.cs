/// <summary>How a reason says an amount: pounds, grouped, with pence only where there are some.</summary>
static class Says
{
    public static string Money(decimal amount) =>
        "£" + amount.ToString("#,0.##", CultureInfo.InvariantCulture);
}

/// <summary>What the command policies ask of a caller, said once.</summary>
static class CallerRules
{
    public static Caller Caller(this ScryPolicyContext context) =>
        context.Services.GetRequiredService<CurrentCaller>().Value;

    /// <summary>The people who work a claim: its adjuster's desk and the supervisors over it.</summary>
    public static bool WorksClaims(this Caller caller) =>
        caller.Is(StaffRole.Adjuster) || caller.Is(StaffRole.Supervisor);
}

/// <summary>
/// Who may open a claim: the desk, taking the call, or the customer, for themself. An adjuster opens
/// claims in their own region only, which is a rule about what the command carries and so is asked
/// once it has been read.
/// </summary>
sealed class LodgeClaimPolicy :
    ICommandReasons<LodgeClaim>,
    ICommandPayloadPolicy<LodgeClaim>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.WorksClaims() ||
            caller.Kind == CallerKind.Policyholder)
        {
            return null;
        }

        return "Claims are lodged by the claims desk, or by the customer.";
    }

    public async ValueTask<string?> Refuse(LodgeClaim command, ScryPolicyContext context, Cancel cancel)
    {
        var caller = context.Caller();
        if (caller.Is(StaffRole.Adjuster) &&
            caller.RegionId != command.RegionId)
        {
            return $"An adjuster lodges claims in their own region, which for you is {caller.Region}.";
        }

        if (caller.Kind != CallerKind.Policyholder)
        {
            return null;
        }

        // A customer claims on a policy of their own. Said as it would be for a policy that is not
        // there, so that nobody learns a number is somebody else's by trying it.
        var number = command.PolicyNumber;
        var holder = caller.Id;
        var theirs = await context.Db.Set<Policy>().AnyAsync(_ => _.Number == number && _.PolicyholderId == holder, cancel);
        return theirs ? null : $"No policy of yours is numbered '{number}'.";
    }
}

/// <summary>A supervisor gives claims out. A closed claim has nobody to be given to.</summary>
// begin-snippet: brindleAssignPolicy
sealed class AssignClaimPolicy :
    ICommandReasons<AssignClaim, Claim>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.Is(StaffRole.Supervisor) ||
            caller.Is(StaffRole.OpsAdmin))
        {
            return null;
        }

        return "Claims are given out by a supervisor.";
    }

    // Decided in the database, row by row, as the member a list reads to draw its button. A row this
    // answers null for may be assigned; any other is told why not, here and when the command is sent.
    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim is not given to anyone."
            : null;
}
// end-snippet

/// <summary>Staff write notes. Legal advice is written by those who may read it.</summary>
sealed class AddNotePolicy :
    ICommandReasons<AddNote>,
    ICommandPayloadPolicy<AddNote>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().IsStaff ? null : "Notes on a file are written by Brindle's staff.";

    public ValueTask<string?> Refuse(AddNote command, ScryPolicyContext context, Cancel cancel)
    {
        if (command.Privileged &&
            !context.Caller().ReadsPrivileged)
        {
            return new("Legal advice is recorded by a supervisor or the fraud team.");
        }

        return new((string?)null);
    }
}

/// <summary>
/// The desk sets a reserve on an open claim, and each person up to their own authority. Whether an
/// amount is within it cannot be known until the amount is read, so that part is asked of the payload.
/// </summary>
// begin-snippet: brindleReservePolicy
sealed class SetReservePolicy :
    ICommandReasons<SetReserve, Claim>,
    ICommandPayloadPolicy<SetReserve>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().WorksClaims() ? null : "Reserves are set by the claims desk.";

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim holds no reserve."
            : null;

    public ValueTask<string?> Refuse(SetReserve command, ScryPolicyContext context, Cancel cancel)
    {
        var limit = context.Caller().AuthorityLimit;
        if (command.Amount > limit)
        {
            return new($"{Says.Money(command.Amount)} is over your authority of {Says.Money(limit)}. A supervisor can set it.");
        }

        return new((string?)null);
    }
}
// end-snippet

/// <summary>The desk withdraws an open claim, and so may the customer whose claim it is.</summary>
sealed class WithdrawClaimPolicy :
    ICommandReasons<WithdrawClaim, Claim>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.WorksClaims() ||
            caller.Kind == CallerKind.Policyholder)
        {
            return null;
        }

        return "A claim is withdrawn by the claims desk, or by the customer.";
    }

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "It is already closed."
            : null;
}

/// <summary>A supervisor reopens a closed claim.</summary>
sealed class ReopenClaimPolicy :
    ICommandReasons<ReopenClaim, Claim>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().Is(StaffRole.Supervisor) ? null : "A closed claim is reopened by a supervisor.";

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Lodged || _.Status == ClaimStatus.Assessing || _.Status == ClaimStatus.Approved
            ? "It is still open."
            : null;
}

/// <summary>The fraud team asks for a claim to be screened again.</summary>
sealed class ScreenClaimPolicy :
    ICommandReasons<ScreenClaim, Claim>
{
    public string? Refuse(ScryPolicyContext context) =>
        context.Caller().Is(StaffRole.FraudAnalyst) ? null : "Screening is run by the fraud team.";

    public Expression<Func<Claim, string?>> RefuseRow(ScryPolicyContext context) =>
        _ => _.Status == ClaimStatus.Declined || _.Status == ClaimStatus.Settled || _.Status == ClaimStatus.Withdrawn
            ? "A closed claim is not screened."
            : null;
}

/// <summary>How a claim arrived is corrected by whoever runs the desk.</summary>
sealed class RecordChannelPolicy :
    ICommandReasons<RecordChannel>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.Is(StaffRole.Supervisor) ||
            caller.Is(StaffRole.OpsAdmin))
        {
            return null;
        }

        return "How a claim arrived is corrected by a supervisor or by operations.";
    }
}

/// <summary>A supervisor, or operations, moves one adjuster's claims to another.</summary>
sealed class ReassignClaimsPolicy :
    ICommandReasons<MoveCaseload>
{
    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Caller();
        if (caller.Is(StaffRole.Supervisor) ||
            caller.Is(StaffRole.OpsAdmin))
        {
            return null;
        }

        return "Claims are moved between adjusters by a supervisor or by operations.";
    }
}
