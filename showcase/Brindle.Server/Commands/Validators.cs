/// <summary>
/// What a claim form can get wrong that its attributes cannot say. Every problem is found and told
/// at once, each against the field it is about, so the form is corrected in one go.
/// </summary>
/// <remarks>
/// FluentValidation rules, run by Scry where a command validator is: after the command's policies,
/// before anything is accepted. A rule that reads the database asks for the request it is validating
/// for with <c>context.Scry()</c>, which is the context the command's policies were handed.
/// </remarks>
// begin-snippet: brindleLodgeValidator
sealed class LodgeClaimValidator :
    AbstractValidator<LodgeClaim>
{
    const int MostLines = 20;
    const int LongestLine = 100;

    public LodgeClaimValidator(DeskClock clock, PublicText text)
    {
        // The policy is read once and says one thing, against whichever field it is about.
        RuleFor(_ => _)
            .CustomAsync(
                async (command, context, cancel) =>
                {
                    var number = command.PolicyNumber;
                    var policy = await context.Scry().Db.Set<Policy>()
                        .Where(_ => _.Number == number)
                        .Select(_ => new {_.StartsOn, _.EndsOn, _.Status})
                        .FirstOrDefaultAsync(cancel);

                    if (policy is null)
                    {
                        context.AddFailure(nameof(LodgeClaim.PolicyNumber), $"No policy is numbered '{number}'.");
                    }
                    else if (policy.Status == PolicyStatus.Cancelled)
                    {
                        context.AddFailure(nameof(LodgeClaim.PolicyNumber), "That policy was cancelled.");
                    }
                    else if (command.LossDate < policy.StartsOn ||
                             command.LossDate > policy.EndsOn)
                    {
                        context.AddFailure(
                            nameof(LodgeClaim.LossDate),
                            $"The policy covered {policy.StartsOn:d MMM yyyy} to {policy.EndsOn:d MMM yyyy}.");
                    }
                });

        RuleFor(_ => _.LossDate)
            .Must(_ => _ <= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .WithMessage("The loss cannot be in the future.");

        RuleFor(_ => _.RegionId)
            .MustAsync((_, id, context, cancel) => context.Scry().Db.Set<Region>().AnyAsync(region => region.Id == id, cancel))
            .WithMessage("Choose the region it happened in.");

        RuleFor(_ => _.Items)
            .NotEmpty()
            .WithMessage("List at least one thing lost or damaged.");

        // The lines are a list of text, which an attribute on the command can hold to neither a
        // count nor a length. A claim lodged by staff has its lines written into one note.
        RuleFor(_ => _.Items)
            .Must(_ => _.Count <= MostLines)
            .WithMessage($"List no more than {MostLines} things. Put the rest in a note.");
        RuleForEach(_ => _.Items)
            .MaximumLength(LongestLine)
            .WithMessage($"Say what this is in {LongestLine} characters or fewer.");

        // What a desk anyone can reach will not have written on it, each against its own field.
        RuleFor(_ => _.Summary).Presentable(text);
        RuleForEach(_ => _.Items).Presentable(text);

        // About the form as a whole: no one field is wrong.
        RuleFor(_ => _)
            .Must(_ => _.Items.Count == _.Amounts.Count)
            .WithMessage("Every line needs a description and an amount.");

        // One error per line that is wrong, naming the line.
        When(
            _ => _.Items.Count == _.Amounts.Count,
            () =>
            {
                RuleForEach(_ => _.Items)
                    .NotEmpty()
                    .WithMessage("Say what this is.");

                RuleForEach(_ => _.Amounts)
                    .GreaterThan(0)
                    .WithMessage("An amount is more than nothing.");
            });
    }
}
// end-snippet

/// <summary>A claim goes to an adjuster who is working, in the region the claim is in.</summary>
sealed class AssignClaimValidator :
    AbstractValidator<AssignClaim>
{
    public AssignClaimValidator() =>
        RuleFor(_ => _.AdjusterId)
            .CustomAsync(
                async (id, context, cancel) =>
                {
                    var db = context.Scry().Db;
                    var adjuster = await db.Set<StaffMember>()
                        .Where(_ => _.Id == id)
                        .Select(_ => new {_.Role, _.Active, _.RegionId, _.Name})
                        .FirstOrDefaultAsync(cancel);
                    if (adjuster is not {Role: StaffRole.Adjuster})
                    {
                        context.AddFailure("Choose an adjuster.");
                        return;
                    }

                    if (!adjuster.Active)
                    {
                        context.AddFailure($"{adjuster.Name} is not working at the moment.");
                    }

                    var claim = context.InstanceToValidate.Id;
                    var region = await db.Set<Claim>()
                        .IgnoreQueryFilters()
                        .Where(_ => _.Id == claim)
                        .Select(_ => _.RegionId)
                        .FirstOrDefaultAsync(cancel);
                    if (region != adjuster.RegionId)
                    {
                        context.AddFailure($"{adjuster.Name} works another region.");
                    }
                });
}

/// <summary>Payments against a claim stay within what has been set aside for it.</summary>
sealed class ProposePaymentValidator :
    AbstractValidator<ProposePayment>
{
    public ProposePaymentValidator(PublicText text)
    {
        RuleFor(_ => _.Payee).Presentable(text);

        RuleFor(_ => _.Amount)
            .CustomAsync(
                async (amount, context, cancel) =>
                {
                    var id = context.InstanceToValidate.ClaimId;
                    var claim = await context.Scry().Db.Set<Claim>()
                        .Where(_ => _.Id == id)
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

                    var total = claim.Committed + amount;
                    if (total > claim.Reserve)
                    {
                        context.AddFailure($"That takes payments to {Says.Money(total)}, past the reserve of {Says.Money(claim.Reserve)}. Raise the reserve first.");
                    }
                });
    }
}

/// <summary>Claims move between two different adjusters, to one who is working.</summary>
sealed class ReassignClaimsValidator :
    AbstractValidator<MoveCaseload>
{
    public ReassignClaimsValidator()
    {
        RuleFor(_ => _.ToAdjusterId)
            .NotEqual(_ => _.FromAdjusterId)
            .WithMessage("Choose someone else to take them.");

        // Who the two are is one read, and nothing is asked of it while they are the same person.
        When(
            _ => _.FromAdjusterId != _.ToAdjusterId,
            () => RuleFor(_ => _)
                .CustomAsync(
                    async (command, context, cancel) =>
                    {
                        var staff = await context.Scry().Db.Set<StaffMember>()
                            .Where(_ => _.Id == command.FromAdjusterId || _.Id == command.ToAdjusterId)
                            .Select(_ => new {_.Id, _.Role, _.Active, _.RegionId, _.Name})
                            .ToListAsync(cancel);
                        var from = staff.FirstOrDefault(_ => _.Id == command.FromAdjusterId);
                        var to = staff.FirstOrDefault(_ => _.Id == command.ToAdjusterId);

                        if (from is not {Role: StaffRole.Adjuster})
                        {
                            context.AddFailure(nameof(MoveCaseload.FromAdjusterId), "Choose the adjuster whose claims are moving.");
                        }

                        if (to is not {Role: StaffRole.Adjuster})
                        {
                            context.AddFailure(nameof(MoveCaseload.ToAdjusterId), "Choose the adjuster taking them.");
                            return;
                        }

                        if (!to.Active)
                        {
                            context.AddFailure(nameof(MoveCaseload.ToAdjusterId), $"{to.Name} is not working at the moment.");
                        }

                        if (from is not null &&
                            from.RegionId != to.RegionId)
                        {
                            context.AddFailure(nameof(MoveCaseload.ToAdjusterId), $"{to.Name} works another region.");
                        }
                    }));
    }
}
