/// <summary>
/// A mask that answers by who is asking. A row policy decides which rows a caller reads; a mask
/// decides, on a row they may read, whether they may read one member of it. Where they may not, the
/// member reads as null wherever a query reads it: returned, filtered on, ordered by or summed.
/// </summary>
/// <remarks>
/// The model marks the member <c>[Masked]</c>, because the mark changes what a client is generated
/// with. The rule is here, on the server, because it reads the caller. <see cref="BrindleScry"/>
/// joins the two.
/// </remarks>
// begin-snippet: brindleCallerMask
abstract class CallerMask<T> :
    IMaskPolicy<T>
{
    public Expression<Func<T, bool>> Visible(ScryPolicyContext context) =>
        Visible(context.Services.GetRequiredService<CurrentCaller>().Value);

    /// <summary>The rows the member is shown on, for that caller. An expression, so it runs in the database.</summary>
    protected abstract Expression<Func<T, bool>> Visible(Caller caller);

    protected static Expression<Func<T, bool>> Everywhere { get; } = _ => true;

    protected static Expression<Func<T, bool>> Nowhere { get; } = _ => false;
}
// end-snippet

/// <summary>A member that is the desk's own business: shown to anyone on the staff, and to nobody else.</summary>
sealed class StaffOnly<T> :
    CallerMask<T>
{
    protected override Expression<Func<T, bool>> Visible(Caller caller) =>
        caller.IsStaff ? Everywhere : Nowhere;
}
