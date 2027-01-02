/// <summary>
/// Holds a command's errors to what a sender may be shown, wherever they came from — the binder's
/// DataAnnotations, a validator, a handler: each names a member the sender set or none, each message is
/// cut to the length a sender is shown, and there are at most <see cref="ScryCommandException.MaxErrors"/>
/// of them.
/// </summary>
static class CommandErrors
{
    /// <summary>
    /// The errors as they are sent, or null where there are none. Throws where one names something the
    /// sender never set, which is a mistake in the server rather than in what was sent.
    /// </summary>
    public static IReadOnlyList<CommandError>? Checked(CommandMeta meta, IReadOnlyList<CommandError> errors, string source)
    {
        if (errors.Count == 0)
        {
            return null;
        }

        var shown = new List<CommandError>(Math.Min(errors.Count, ScryCommandException.MaxErrors));
        foreach (var error in errors.Take(ScryCommandException.MaxErrors))
        {
            if (error.Member is { } member)
            {
                var property = meta.Payload.FirstOrDefault(_ => _.Name == member) ??
                               throw new InvalidOperationException($"{source} named '{member}', which is not in the payload of command '{meta.Name}'. An error names a member the sender set, or none.");
                if (error.Index is not null &&
                    Schema.ExposableCollectionElement(property.PropertyType) is null)
                {
                    throw new InvalidOperationException($"{source} named an element of '{member}' in the payload of command '{meta.Name}', which is not a list.");
                }
            }
            else if (error.Index is not null)
            {
                throw new InvalidOperationException($"{source} named an element, of no member, in the payload of command '{meta.Name}'. An index is of a list member.");
            }

            if (error.Index is < 0)
            {
                throw new InvalidOperationException($"{source} named element {error.Index} of '{error.Member}' in the payload of command '{meta.Name}'. An index counts from zero.");
            }

            shown.Add(error with
            {
                Message = Shown(error.Message)
            });
        }

        return shown;
    }

    /// <summary>The message a payload's refusal says all its errors in.</summary>
    public static string Refusal(CommandMeta meta, IReadOnlyList<CommandError> errors) =>
        $"The payload of command '{meta.Name}' is not valid: {Joined(errors)}";

    /// <summary>
    /// The errors' messages, one after another, each said once: a rule about two members is an error
    /// beside each of them, and the message names neither.
    /// </summary>
    public static string Joined(IEnumerable<CommandError> errors) =>
        string.Join(' ', errors.Select(_ => _.Message).Distinct());

    static string Shown(string message)
    {
        if (message.Length <= ScryCommandException.MaxMessageLength)
        {
            return message;
        }

        return string.Concat(message.AsSpan(0, ScryCommandException.MaxMessageLength), "…");
    }
}
