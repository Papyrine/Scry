namespace Scry;

/// <summary>
/// Decides whether a caller may lift the model's query filters with <c>IgnoreQueryFilters()</c>:
/// asked on every query that does, and a query from a caller it refuses is refused, as a 403, rather
/// than answered with the filtered rows. Attach with
/// <see cref="ScryOptions.AllowIgnoringQueryFilters{TPolicy}(string[])"/>.
/// </summary>
/// <remarks>
/// Resolved from the request's services where it was registered and constructed otherwise, as a row
/// policy is. Identity comes from the authenticated principal reached through
/// <see cref="ScryPolicyContext.Services"/>, never from a header, which the client chooses. Not asked
/// of a command that finds its row past the filters: who may send one is its own policy's to say.
/// </remarks>
// begin-snippet: queryFilterPolicyInterface
public interface IQueryFilterPolicy
{
    bool Allow(ScryPolicyContext context);
}
// end-snippet
