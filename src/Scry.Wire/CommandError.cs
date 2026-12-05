namespace Scry;

/// <summary>
/// One thing wrong with a command, as its sender is shown it: what was wrong and, where it is about one
/// value the sender set, which. Carried by a failed <see cref="CommandReceipt"/> and by the refusal of a
/// payload that broke the command's own rules, so a form can put each message beside the field it is
/// about and show the rest above them all.
/// </summary>
/// <param name="Message">What was wrong, for a person to read: host text, shown as written.</param>
/// <remarks>
/// The optional members are init properties rather than positional ones: the writer omits them when
/// null, and a positional member is one the reader requires.
/// </remarks>
// begin-snippet: wireCommandError
public sealed record CommandError(string Message)
{
    /// <summary>
    /// The payload member the error is about, by the name introspection gives it — the command class's
    /// own property name — or null for an error about the command as a whole.
    /// </summary>
    public string? Member { get; init; }

    /// <summary>
    /// The element of a list <see cref="Member"/> the error is about, counted from zero, or null for an
    /// error about the member as a whole.
    /// </summary>
    public int? Index { get; init; }
}
// end-snippet
