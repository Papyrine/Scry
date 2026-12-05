namespace Scry;

/// <summary>
/// Decides where a <c>[Masked]</c> member of <typeparamref name="TEntity"/> is shown: the rows on which
/// this caller may read it, as an expression, so it runs in the database. Elsewhere the member reads as
/// null — a navigation as no row, a collection as no elements — wherever a query reads it, so a filter,
/// an ordering or an aggregate over it says nothing a returned value would not.
/// </summary>
/// <remarks>
/// <para>
/// Asked once per call, with the caller's context, however many members and rows it decides. A rule
/// about the caller alone answers <c>_ =&gt; true</c> or <c>_ =&gt; false</c>; one about the row reads its
/// columns; one that needs another table reads it through a set captured from
/// <see cref="ScryPolicyContext.Db"/>, which the database answers as a subquery.
/// </para>
/// <para>
/// Fails closed: where the database cannot say the condition is true — a comparison with a null — the
/// member is hidden. Attach with <c>[Masked&lt;TPolicy&gt;]</c> or
/// <see cref="ScryOptions.AddMaskPolicy{TEntity, TPolicy}"/>; one policy may decide several members, and
/// is resolved from the request's services where it was registered, as a row policy is.
/// </para>
/// </remarks>
// begin-snippet: maskPolicyInterface
public interface IMaskPolicy<TEntity>
{
    Expression<Func<TEntity, bool>> Visible(ScryPolicyContext context);
}
// end-snippet
