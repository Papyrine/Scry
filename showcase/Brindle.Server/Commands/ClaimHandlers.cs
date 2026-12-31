/// <summary>The days Brindle promises each stage of a claim will take.</summary>
static class Promise
{
    public static DateTimeOffset For(ClaimStatus status, DateTimeOffset from) =>
        from.AddDays(Days(status));

    static int Days(ClaimStatus status) =>
        status switch
        {
            ClaimStatus.Lodged => 10,
            ClaimStatus.Assessing => 21,
            _ => 28
        };

    /// <summary>The same rule as rows, for a client to read: a stage still being worked, and its days.</summary>
    public static IReadOnlyList<ServicePromise> Rows { get; } =
    [
        .. new[] {ClaimStatus.Lodged, ClaimStatus.Assessing, ClaimStatus.Approved}
            .Select(_ => new ServicePromise
            {
                Stage = _,
                Days = Days(_)
            })
    ];
}

/// <summary>
/// Opens the claim. Every check has passed by now: who is asking, the form's attributes, and the
/// validator. What is left is the write.
/// </summary>
// begin-snippet: brindleLodgeHandler
sealed class LodgeClaimHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<LodgeClaim, ClaimLodged>
{
    public async Task<ClaimLodged> Handle(LodgeClaim command, ScryCommandContext context, Cancel cancel)
    {
        var now = clock.GetUtcNow();
        var policy = await data.Policies.SingleAsync(_ => _.Number == command.PolicyNumber, cancel);
        var who = caller.Value;

        var claim = new Claim
        {
            PolicyId = policy.Id,
            RegionId = command.RegionId,

            // Whoever took the call keeps it, where that is an adjuster.
            AdjusterId = who.Is(StaffRole.Adjuster) ? who.Id : null,
            Status = ClaimStatus.Lodged,
            LossType = command.LossType,
            LossDate = command.LossDate,
            LodgedAt = now,

            // A client of the first contract sends none, and the desk took every claim by phone then.
            Channel = command.Channel ?? Channel.Phone,
            DueAt = Promise.For(ClaimStatus.Lodged, now),
            Summary = command.Summary,
            ClaimedAmount = command.Amounts.Sum(),

            // Not yet numbered: the number is made from the key, which the database gives.
            Number = $"NEW-{context.CommandId:N}"[..16]
        };
        data.Claims.Add(claim);

        // Saved here, to learn the key. The host runs each command in a transaction, so this save
        // and the one after it are kept together or not at all.
        await data.SaveChangesAsync(cancel);
        claim.Number = $"BR-{now.Year}-{claim.Id:000000}";

        if (who.IsStaff)
        {
            var lines = command.Items.Zip(command.Amounts, (item, amount) => $"{item.Trim()} ({Says.Money(amount)})");
            data.ClaimNotes.Add(
                new()
                {
                    ClaimId = claim.Id,
                    AuthorId = who.Id,
                    WrittenAt = now,
                    Text = $"Lodged by phone. Claimed: {string.Join("; ", lines)}."
                });
        }

        await data.SaveChangesAsync(cancel);
        return new()
        {
            Id = claim.Id,
            Number = claim.Number
        };
    }
}
// end-snippet

sealed class AssignClaimHandler(ClaimsContext data, DeskClock clock) :
    ICommandHandler<AssignClaim>
{
    public async Task Handle(AssignClaim command, ScryCommandContext context, Cancel cancel)
    {
        var claim = await data.Claims.SingleAsync(_ => _.Id == command.Id, cancel);
        claim.AdjusterId = command.AdjusterId;

        // A claim nobody had looked at starts being assessed when somebody is given it.
        if (claim.Status == ClaimStatus.Lodged)
        {
            claim.Status = ClaimStatus.Assessing;
            claim.DueAt = Promise.For(ClaimStatus.Assessing, clock.GetUtcNow());
        }
    }
}

sealed class RecordChannelHandler(ClaimsContext data) :
    ICommandHandler<RecordChannel>
{
    public async Task Handle(RecordChannel command, ScryCommandContext context, Cancel cancel)
    {
        var claim = await data.Claims.SingleAsync(_ => _.Id == command.Id, cancel);
        claim.Channel = command.Channel;
    }
}

// begin-snippet: brindleNoteHandler
sealed class AddNoteHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<AddNote>
{
    // No save: the pipeline saves the request's context once this returns, and the save is what
    // tells every live query reading the claim's notes to run again.
    public Task Handle(AddNote command, ScryCommandContext context, Cancel cancel)
    {
        data.ClaimNotes.Add(
            new()
            {
                ClaimId = command.ClaimId,
                AuthorId = caller.Value.Id,
                WrittenAt = clock.GetUtcNow(),
                Text = command.Text.Trim(),
                Privileged = command.Privileged
            });
        return Task.CompletedTask;
    }
}
// end-snippet

sealed class SetReserveHandler(ClaimsContext data) :
    ICommandHandler<SetReserve>
{
    public async Task Handle(SetReserve command, ScryCommandContext context, Cancel cancel)
    {
        var claim = await data.Claims.SingleAsync(_ => _.Id == command.ClaimId, cancel);
        claim.Reserve = command.Amount;
    }
}

sealed class WithdrawClaimHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<WithdrawClaim>
{
    public async Task Handle(WithdrawClaim command, ScryCommandContext context, Cancel cancel)
    {
        var claim = await data.Claims.SingleAsync(_ => _.Id == command.Id, cancel);
        claim.Status = ClaimStatus.Withdrawn;
        claim.Reserve = 0;

        var who = caller.Value;
        if (who.IsStaff)
        {
            data.ClaimNotes.Add(
                new()
                {
                    ClaimId = claim.Id,
                    AuthorId = who.Id,
                    WrittenAt = clock.GetUtcNow(),
                    Text = $"Withdrawn: {command.Reason.Trim()}"
                });
        }
    }
}

sealed class ReopenClaimHandler(ClaimsContext data, CurrentCaller caller, DeskClock clock) :
    ICommandHandler<ReopenClaim>
{
    public async Task Handle(ReopenClaim command, ScryCommandContext context, Cancel cancel)
    {
        // The command found its row past the archive's filter, and so must this.
        var claim = await data.Claims
            .IgnoreQueryFilters([ClaimsContext.ArchivedFilter])
            .SingleAsync(_ => _.Id == command.Id, cancel);
        var now = clock.GetUtcNow();
        claim.Status = ClaimStatus.Assessing;
        claim.Archived = false;
        claim.DueAt = Promise.For(ClaimStatus.Assessing, now);
        data.ClaimNotes.Add(
            new()
            {
                ClaimId = claim.Id,
                AuthorId = caller.Value.Id,
                WrittenAt = now,
                Text = "Reopened for another look."
            });
    }
}

sealed class ProposePaymentHandler(ClaimsContext data, DeskClock clock) :
    ICommandHandler<ProposePayment, PaymentProposed>
{
    public async Task<PaymentProposed> Handle(ProposePayment command, ScryCommandContext context, Cancel cancel)
    {
        var payment = new Payment
        {
            ClaimId = command.ClaimId,
            Amount = command.Amount,
            Payee = command.Payee.Trim(),
            Status = PaymentStatus.Proposed,
            ProposedAt = clock.GetUtcNow()
        };
        data.Payments.Add(payment);
        await data.SaveChangesAsync(cancel);
        return new()
        {
            Id = payment.Id
        };
    }
}

// begin-snippet: brindleApproveHandler
sealed class ApprovePaymentHandler(ClaimsContext data, CurrentCaller caller) :
    ICommandHandler<ApprovePayment>
{
    public async Task Handle(ApprovePayment command, ScryCommandContext context, Cancel cancel)
    {
        // The row was found through the caller's row policies and passed the command's own rule,
        // in one query, before this ran. So it is there, it is theirs to read, it is waiting for
        // approval and it is within their authority: nothing here checks any of that again.
        var payment = await data.Payments.SingleAsync(_ => _.Id == command.Id, cancel);
        payment.Status = PaymentStatus.Approved;
        payment.ApprovedById = caller.Value.Id;

        var claim = await data.Claims.SingleAsync(_ => _.Id == payment.ClaimId, cancel);
        if (claim.Status == ClaimStatus.Assessing)
        {
            claim.Status = ClaimStatus.Approved;
        }
    }
}
// end-snippet
