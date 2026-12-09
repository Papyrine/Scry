/// <summary>
/// A stand-in for knowing who is calling, so that the sample has callers with names to keep a command
/// mailbox under. <b>A demonstration, and not a pattern to copy</b>: it takes whoever a header says
/// the caller is, with no password and no proof.
/// </summary>
/// <remarks>
/// A mailbox is addressed to a caller, so whoever can claim a name can read what was sent under it. A
/// real application has those names already: they come from its authentication, and
/// <see cref="ScryOptions.Caller"/> reads them off the authenticated principal, which is what it does
/// unless told otherwise. This reads one from the request by the shortest route a console client can
/// take, so that the sample can show the mailbox without also being a sample of authentication.
/// </remarks>
static class DemoCaller
{
    /// <summary>The header the console client names itself in: <c>--as alice</c>.</summary>
    public const string Header = "X-Demo-User";

    /// <summary>Whoever the header says. Nobody where there is none, and a command sent by nobody is kept in no mailbox.</summary>
    public static string? Name(HttpContext context)
    {
        var name = context.Request.Headers[Header].ToString();
        if (Valid(name))
        {
            return name;
        }

        return null;
    }

    /// <summary>Whether a name is short and plain: a few letters, digits, dots or dashes. It is written onto a page and into a cookie.</summary>
    public static bool Valid(string? name) =>
        name is {Length: > 0 and <= 40} &&
        name.All(_ => char.IsAsciiLetterOrDigit(_) || _ is '.' or '-');
}
