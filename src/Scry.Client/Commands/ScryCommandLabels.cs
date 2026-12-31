namespace Scry;

/// <summary>
/// What each kind of command is called where a person sees it: in <see cref="ScryClient.PendingWork"/>,
/// as <see cref="ScryPendingCommand.Label"/>. A command with no label of its own is called by its name
/// and the row it acts on, such as "SetEmployeeStatus · Employee 3".
/// </summary>
/// <remarks>
/// A label is made from the command itself, typed as the generated class. For a command this client
/// sent, that is the instance it sent. For one the caller sent from somewhere else, which the command
/// mailbox lists, it is the payload the server kept, read into the generated class. A label that throws,
/// or a payload this client cannot read, falls back to the name and row.
/// </remarks>
public sealed class ScryCommandLabels
{
    ConcurrentDictionary<string, Labeller> labellers = new();

    /// <summary>Labels every <typeparamref name="TCommand"/> with what <paramref name="label"/> makes of it.</summary>
    /// <remarks>Adding a label for a command that has one replaces it.</remarks>
    /// <typeparam name="TCommand">A generated command class.</typeparam>
    /// <param name="label">Makes the label from the command.</param>
    /// <returns>These labels, to add the next one.</returns>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Trimmed.Model)]
    public ScryCommandLabels Add<TCommand>(Func<TCommand, string> label)
        where TCommand : class
    {
        var model = ScryCommandModels.Of(typeof(TCommand));
        labellers[model.Name] = new(
            _ => label((TCommand) _),
            _ => label(_.Deserialize<TCommand>(ScryJson.Options) ?? throw new JsonException("The payload is null.")));
        return this;
    }

    // A command this client sent, labelled from the instance it sent.
    internal string For(object command, ScryCommandAttribute model, IReadOnlyList<string?> keys)
    {
        if (labellers.TryGetValue(model.Name, out var labeller) &&
            Made(() => labeller.FromCommand(command)) is { } made)
        {
            return made;
        }

        return Default(model.Name, model.Target, keys);
    }

    // A command the mailbox listed, labelled from the payload the server kept.
    internal string For(string command, string? target, IReadOnlyList<string?> keys, JsonElement? payload)
    {
        if (payload is { } json &&
            labellers.TryGetValue(command, out var labeller) &&
            Made(() => labeller.FromPayload(json)) is { } made)
        {
            return made;
        }

        return Default(command, target, keys);
    }

    // A label is for a person to read, and nothing the client does depends on it: one that fails is
    // left out rather than allowed to stop a command being listed.
    static string? Made(Func<string> label)
    {
        try
        {
            return label();
        }
        catch
        {
            return null;
        }
    }

    static string Default(string command, string? target, IReadOnlyList<string?> keys)
    {
        if (target is null)
        {
            return command;
        }

        return $"{command} · {target} {string.Join(", ", keys)}";
    }

    record Labeller(Func<object, string> FromCommand, Func<JsonElement, string> FromPayload);
}
