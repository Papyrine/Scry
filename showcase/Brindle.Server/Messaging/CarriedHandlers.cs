using Microsoft.Extensions.Options;
using Wolverine;

namespace Brindle.Server;

/// <summary>How the worker's slow work is paced. A demonstration's stand-ins for a bank and a screening service.</summary>
public sealed class WorkOptions
{
    /// <summary>How long the bank takes to take a payment.</summary>
    public TimeSpan BankDelay { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>How long a screening run takes.</summary>
    public TimeSpan ScreeningDelay { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Sends an approved payment to the bank. An ordinary Wolverine handler, run by the worker: the API
/// checked who was asking and which payment before it handed this on, and tells the person who asked
/// how it ended once this returns.
/// </summary>
// begin-snippet: brindleIssueHandler
public static class IssuePaymentHandler
{
    public static async Task Handle(IssuePayment command, ClaimsContext data, IOptions<WorkOptions> work, TimeProvider clock, Cancel cancel)
    {
        var payment = await data.Payments
            .IgnoreQueryFilters()
            .SingleAsync(_ => _.Id == command.Id, cancel);

        // A bus delivers at least once. A payment already issued is left as it is, so being handed
        // the same command again sends nothing to the bank twice.
        if (payment.Status != PaymentStatus.Approved)
        {
            return;
        }

        // The bank.
        await Task.Delay(work.Value.BankDelay, cancel);

        var now = clock.GetUtcNow();
        payment.Status = PaymentStatus.Issued;
        payment.IssuedAt = now;
        payment.Reference = $"BACS-{now:yyMMdd}-{payment.Id:000000}";
        await data.SaveChangesAsync(cancel);
    }
}
// end-snippet

/// <summary>Runs the fraud screening over a claim, and writes the score it came to.</summary>
public static class ScreenClaimHandler
{
    public static async Task Handle(ScreenClaim command, ClaimsContext data, IOptions<WorkOptions> work, Cancel cancel)
    {
        var claim = await data.Claims
            .IgnoreQueryFilters()
            .Include(_ => _.Policy)
            .SingleAsync(_ => _.Id == command.Id, cancel);
        var earlier = await data.Claims
            .IgnoreQueryFilters()
            .CountAsync(_ => _.PolicyId == claim.PolicyId && _.Id != claim.Id, cancel);

        await Task.Delay(work.Value.ScreeningDelay, cancel);

        claim.FraudScore = Score(claim, earlier);
        await data.SaveChangesAsync(cancel);
    }

    // A stand-in for a model: the same claim always scores the same, and the things that raise a
    // real score raise this one.
    static int Score(Claim claim, int earlier)
    {
        var score = 5;

        // Claimed close to everything the policy covers.
        if (claim.Policy is { SumInsured: > 0 } policy &&
            claim.ClaimedAmount > policy.SumInsured * 0.5m)
        {
            score += 30;
        }

        // Lodged long after it happened.
        var waited = DateOnly.FromDateTime(claim.LodgedAt.UtcDateTime).DayNumber - claim.LossDate.DayNumber;
        score += Math.Clamp(waited * 2, 0, 20);

        // A policy that claims often.
        score += Math.Min(earlier * 12, 36);

        if (claim.LossType == LossType.Theft)
        {
            score += 8;
        }

        return Math.Clamp(score, 0, 100);
    }
}

/// <summary>Moves one adjuster's open claims to another, and answers with how many moved.</summary>
// begin-snippet: brindleReassignHandler
public static class ReassignClaimsHandler
{
    public static async Task Handle(ReassignClaims command, ClaimsContext data, IMessageContext context, Cancel cancel)
    {
        // One statement, however many claims. Run twice, the second moves none.
        var moved = await data.Claims
            .Where(_ => _.AdjusterId == command.FromAdjusterId)
            .Where(_ => _.Status == ClaimStatus.Lodged || _.Status == ClaimStatus.Assessing || _.Status == ClaimStatus.Approved)
            .ExecuteUpdateAsync(_ => _.SetProperty(claim => claim.AdjusterId, command.ToAdjusterId), cancel);

        // What a handler returns, Wolverine sends on as another message. So the command's result
        // is handed over this way, and reaches whoever sent the command as its outcome.
        context.SetScryResult(
            new ClaimsReassigned
            {
                Count = moved
            });
    }
}
// end-snippet
