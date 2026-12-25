/// <summary>
/// A customer's own details. Each is shown to the customer on their own row, and to the part of the
/// staff whose work needs it. A repair firm may read the customer whose job it has, to ring them, and
/// reads none of these.
/// </summary>
// begin-snippet: brindlePolicyholderMask
abstract class PolicyholderMask :
    CallerMask<Policyholder>
{
    protected sealed override Expression<Func<Policyholder, bool>> Visible(Caller caller)
    {
        if (caller.Kind == CallerKind.Policyholder)
        {
            // Their own row and no other. The row policy already keeps a customer to that row; saying
            // it again here means the value does not depend on the policy staying as it is.
            var holder = caller.Id;
            return _ => _.Id == holder;
        }

        return caller.IsStaff && ToStaff(caller) ? Everywhere : Nowhere;
    }

    /// <summary>Whether that member of staff reads it.</summary>
    protected abstract bool ToStaff(Caller caller);
}

/// <summary>Where settlements are paid: finance, who pay into it.</summary>
sealed class BankDetailsMask :
    PolicyholderMask
{
    protected override bool ToStaff(Caller caller) =>
        caller.Is(StaffRole.Finance);
}
// end-snippet

/// <summary>A date of birth tells two customers of one name apart, so the whole desk reads it.</summary>
sealed class BirthDateMask :
    PolicyholderMask
{
    protected override bool ToStaff(Caller caller) =>
        true;
}

/// <summary>The government identifier: the fraud team, who check it, and the privacy officer, who answers for it.</summary>
sealed class NationalIdMask :
    PolicyholderMask
{
    protected override bool ToStaff(Caller caller) =>
        caller.Is(StaffRole.FraudAnalyst) || caller.Is(StaffRole.PrivacyOfficer);
}
