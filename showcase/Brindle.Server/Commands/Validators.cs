/// <summary>
/// What a claim form can get wrong that its attributes cannot say. Every problem is found and told
/// at once, each against the field it is about, so the form is corrected in one go.
/// </summary>
// begin-snippet: brindleLodgeValidator
sealed class LodgeClaimValidator(TimeProvider clock) :
    ICommandValidator<LodgeClaim>
{
    public async ValueTask Validate(LodgeClaim command, ScryCommandErrors<LodgeClaim> errors, ScryPolicyContext context, Cancel cancel)
    {
        var number = command.PolicyNumber;
        var policy = await context.Db.Set<Policy>()
            .Where(_ => _.Number == number)
            .Select(_ => new {_.StartsOn, _.EndsOn, _.Status})
            .FirstOrDefaultAsync(cancel);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        if (policy is null)
        {
            errors.Add(_ => _.PolicyNumber, $"No policy is numbered '{number}'.");
        }
        else if (policy.Status == PolicyStatus.Cancelled)
        {
            errors.Add(_ => _.PolicyNumber, "That policy was cancelled.");
        }
        else if (command.LossDate < policy.StartsOn ||
                 command.LossDate > policy.EndsOn)
        {
            errors.Add(_ => _.LossDate, $"The policy covered {policy.StartsOn:d MMM yyyy} to {policy.EndsOn:d MMM yyyy}.");
        }

        if (command.LossDate > today)
        {
            errors.Add(_ => _.LossDate, "The loss cannot be in the future.");
        }

        if (!await context.Db.Set<Region>().AnyAsync(_ => _.Id == command.RegionId, cancel))
        {
            errors.Add(_ => _.RegionId, "Choose the region it happened in.");
        }

        if (command.Items.Count == 0)
        {
            errors.Add(_ => _.Items, "List at least one thing lost or damaged.");
        }

        if (command.Items.Count != command.Amounts.Count)
        {
            // About the form as a whole: no one field is wrong.
            errors.Add("Every line needs a description and an amount.");
            return;
        }

        // One error per line that is wrong, naming the line.
        for (var index = 0; index < command.Items.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(command.Items[index]))
            {
                errors.Add(_ => _.Items, index, "Say what this is.");
            }

            if (command.Amounts[index] <= 0)
            {
                errors.Add(_ => _.Amounts, index, "An amount is more than nothing.");
            }
        }
    }
}
// end-snippet

/// <summary>A claim goes to an adjuster who is working, in the region the claim is in.</summary>
sealed class AssignClaimValidator :
    ICommandValidator<AssignClaim>
{
    public async ValueTask Validate(AssignClaim command, ScryCommandErrors<AssignClaim> errors, ScryPolicyContext context, Cancel cancel)
    {
        var adjuster = await context.Db.Set<StaffMember>()
            .Where(_ => _.Id == command.AdjusterId)
            .Select(_ => new {_.Role, _.Active, _.RegionId, _.Name})
            .FirstOrDefaultAsync(cancel);
        if (adjuster is not {Role: StaffRole.Adjuster})
        {
            errors.Add(_ => _.AdjusterId, "Choose an adjuster.");
            return;
        }

        if (!adjuster.Active)
        {
            errors.Add(_ => _.AdjusterId, $"{adjuster.Name} is not working at the moment.");
        }

        var region = await context.Db.Set<Claim>()
            .IgnoreQueryFilters()
            .Where(_ => _.Id == command.Id)
            .Select(_ => _.RegionId)
            .FirstOrDefaultAsync(cancel);
        if (region != adjuster.RegionId)
        {
            errors.Add(_ => _.AdjusterId, $"{adjuster.Name} works another region.");
        }
    }
}

/// <summary>Payments against a claim stay within what has been set aside for it.</summary>
sealed class ProposePaymentValidator :
    ICommandValidator<ProposePayment>
{
    public async ValueTask Validate(ProposePayment command, ScryCommandErrors<ProposePayment> errors, ScryPolicyContext context, Cancel cancel)
    {
        var claim = await context.Db.Set<Claim>()
            .Where(_ => _.Id == command.ClaimId)
            .Select(
                _ => new
                {
                    _.Reserve,
                    Committed = _.Payments
                        .Where(payment => payment.Status != PaymentStatus.Failed)
                        .Sum(payment => (decimal?)payment.Amount) ?? 0
                })
            .FirstOrDefaultAsync(cancel);
        if (claim is null)
        {
            return;
        }

        var total = claim.Committed + command.Amount;
        if (total > claim.Reserve)
        {
            errors.Add(
                _ => _.Amount,
                $"That takes payments to {Says.Money(total)}, past the reserve of {Says.Money(claim.Reserve)}. Raise the reserve first.");
        }
    }
}

/// <summary>Claims move between two different adjusters, to one who is working.</summary>
sealed class ReassignClaimsValidator :
    ICommandValidator<ReassignClaims>
{
    public async ValueTask Validate(ReassignClaims command, ScryCommandErrors<ReassignClaims> errors, ScryPolicyContext context, Cancel cancel)
    {
        if (command.FromAdjusterId == command.ToAdjusterId)
        {
            errors.Add(_ => _.ToAdjusterId, "Choose someone else to take them.");
            return;
        }

        var staff = await context.Db.Set<StaffMember>()
            .Where(_ => _.Id == command.FromAdjusterId || _.Id == command.ToAdjusterId)
            .Select(_ => new {_.Id, _.Role, _.Active, _.RegionId, _.Name})
            .ToListAsync(cancel);
        var from = staff.FirstOrDefault(_ => _.Id == command.FromAdjusterId);
        var to = staff.FirstOrDefault(_ => _.Id == command.ToAdjusterId);

        if (from is not {Role: StaffRole.Adjuster})
        {
            errors.Add(_ => _.FromAdjusterId, "Choose the adjuster whose claims are moving.");
        }

        if (to is not {Role: StaffRole.Adjuster})
        {
            errors.Add(_ => _.ToAdjusterId, "Choose the adjuster taking them.");
            return;
        }

        if (!to.Active)
        {
            errors.Add(_ => _.ToAdjusterId, $"{to.Name} is not working at the moment.");
        }

        if (from is not null &&
            from.RegionId != to.RegionId)
        {
            errors.Add(_ => _.ToAdjusterId, $"{to.Name} works another region.");
        }
    }
}
