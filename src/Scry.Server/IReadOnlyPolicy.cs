namespace Scry;

/// <summary>
/// Decides whether the server takes commands right now: null where it does, and otherwise the reason it
/// does not, which every caller is shown. While it answers a reason, every command not marked
/// <c>[Command(WhileReadOnly = true)]</c> is refused with it, and reads as refused with it everywhere a
/// caller asks what it may do. Attach with <see cref="ScryOptions.UseReadOnlyPolicy{TPolicy}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Asked once per call that needs it: on every command sent, before the command's own policy; on every
/// read of what a caller may do; and on every query projecting a command's capability, so a live query
/// asks again on every run. Synchronous for that reason, as the rules a query composes are: a host that
/// keeps the switch in the database reads it here, once per call, or keeps it somewhere quicker to ask.
/// </para>
/// <para>
/// Resolved from the request's services where it was registered and constructed otherwise, as a row
/// policy is. The reason is host text, shown as written, so it says nothing a caller may not be told.
/// </para>
/// </remarks>
// begin-snippet: readOnlyPolicyInterface
public interface IReadOnlyPolicy
{
    string? ReadOnly(ScryPolicyContext context);
}
// end-snippet
