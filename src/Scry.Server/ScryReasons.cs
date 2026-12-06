namespace Scry;

/// <summary>
/// What a row reason expression may call to put a reason together from fixed phrases. See
/// <see cref="ICommandReasons{TCommand, TEntity}"/>.
/// </summary>
public static class ScryReasons
{
    /// <summary>
    /// The items that are not null, joined by <paramref name="separator"/> after
    /// <paramref name="prefix"/>; null where every item is, so a row with nothing to list is not
    /// refused for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written inside a row reason expression, where each item is a reason of its own — most often a
    /// phrase chosen by a condition, <c>_.Scope == null ? "Scope" : null</c> — and run in the database,
    /// where it is written out as SQL can read it. The items are written in the call, so the server
    /// can see each: an array made before the expression is refused.
    /// </para>
    /// <para>
    /// The prefix and the separator are fixed: a literal, or a value the policy worked out first.
    /// </para>
    /// </remarks>
    public static string? List(string prefix, string separator, params string?[] items)
    {
        var present = items.Where(_ => _ is not null).ToList();
        if (present.Count == 0)
        {
            return null;
        }

        return prefix + string.Join(separator, present);
    }
}
