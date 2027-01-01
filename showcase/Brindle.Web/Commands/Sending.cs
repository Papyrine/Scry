namespace Brindle.Web.Commands;

/// <summary>
/// One form's dealings with the server: what is being sent, and what came back that the person who
/// sent it should read. Every command in the app goes through one of these, so each kind of answer
/// is shown the same way wherever it is given.
/// </summary>
public sealed class Sending
{
    /// <summary>The name of what is being sent, while it is.</summary>
    public string? Busy { get; private set; }

    /// <summary>
    /// What a form's button is marked with while something is being sent. It keeps the focus, which
    /// one that was disabled would lose, and what it sends is not sent twice.
    /// </summary>
    public string? Waits
    {
        get
        {
            if (Busy is null)
            {
                return null;
            }

            return "true";
        }
    }

    /// <summary>Why the last one was not done, in the server's words, where it was about the whole command.</summary>
    public string? Error { get; private set; }

    /// <summary>Something to say that is not a failure: that the work was accepted and is under way.</summary>
    public string? Note { get; private set; }

    /// <summary>What was wrong with what was typed, each naming the member of the command it is about.</summary>
    public IReadOnlyList<CommandError> Errors { get; private set; } = [];

    /// <summary>What the server said of one field, or of one line of a list.</summary>
    public string? For(string member, int? index = null) =>
        Errors.FirstOrDefault(_ => _.Member == member && _.Index == index)?.Message;

    public void Clear()
    {
        Error = null;
        Note = null;
        Errors = [];
    }

    /// <summary>
    /// Sends one command and sorts its answer. The outcome is handed back where the command was done
    /// or accepted, and null where it was not, with the reason kept here to be shown.
    /// </summary>
    // begin-snippet: brindleSending
    public async Task<ScryCommandOutcome?> Send(string name, Func<Task<ScryCommandOutcome>> send, string? pending = null)
    {
        Clear();
        Busy = name;
        try
        {
            var outcome = await send();
            switch (outcome.Status)
            {
                case ScryCommandStatus.Completed:
                    return outcome;

                // Accepted, which is every check passed, and handed to the worker. The app carries
                // on: the command is listed under Work until it ends.
                case ScryCommandStatus.Pending:
                    Note = pending ?? "Sent. It is listed under Work until it is done.";
                    return outcome;

                // Refused or failed, as an outcome and not an exception.
                default:
                    Refused(outcome);
                    return null;
            }
        }
        catch (ScryPermissionException exception)
        {
            // A refusal for who is asking, or for what they asked for. Its words are written for
            // the person, by the policy that refused.
            Error = exception.Message;
            return null;
        }
        catch (ScryRequestException exception)
        {
            Error = exception.Message;
            return null;
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>
    /// What became of a command answered as pending: whether it was done. Where it was not, the
    /// reason is kept to be shown just as it would have been had it come at once, which is what a
    /// refusal from a slow server is owed.
    /// </summary>
    public bool Ended(ScryCommandOutcome outcome)
    {
        Clear();
        if (outcome.Status == ScryCommandStatus.Completed)
        {
            return true;
        }

        Refused(outcome);
        return false;
    }

    // The reason a policy gave, or what a validator found wrong with each field.
    void Refused(ScryCommandOutcome outcome)
    {
        Errors = outcome.Errors;
        Error = Errors.Any(_ => _.Member is not null) ? null : outcome.Error ?? "It could not be done.";
    }
    // end-snippet
}
