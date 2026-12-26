/// <summary>
/// A row policy that answers by who is asking. Each kind of caller gets a rule of its own, and the
/// default for every one of them is no rows: a source is closed to a kind of caller until its policy
/// says what that kind may read.
/// </summary>
/// <remarks>
/// A policy narrows before any operator the client sent, so nothing a client writes can widen it.
/// Each rule is an expression over the row, which the server composes into the query: it runs in the
/// database, on an index, and a row the caller may not read is never loaded.
/// </remarks>
// begin-snippet: brindleCallerPolicy
abstract class CallerPolicy<T> :
    IReturnablePolicy<T>
{
    public IQueryable<T> Filter(IQueryable<T> source, ScryPolicyContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        return caller.Kind switch
        {
            CallerKind.Staff => ForStaff(source, caller, context),
            CallerKind.Supplier => ForSupplier(source, caller.Id, context),
            CallerKind.Policyholder => ForPolicyholder(source, caller.Id, context),
            _ => source.Where(_ => false)
        };
    }

    protected virtual IQueryable<T> ForStaff(IQueryable<T> source, Caller caller, ScryPolicyContext context) =>
        source.Where(_ => false);

    protected virtual IQueryable<T> ForSupplier(IQueryable<T> source, int supplier, ScryPolicyContext context) =>
        source.Where(_ => false);

    protected virtual IQueryable<T> ForPolicyholder(IQueryable<T> source, int holder, ScryPolicyContext context) =>
        source.Where(_ => false);
}
// end-snippet
