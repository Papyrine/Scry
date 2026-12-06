/// <summary>
/// Asks a host's <see cref="IReadOnlyPolicy"/> whether the server takes commands right now.
/// </summary>
static class ReadOnlyPolicy
{
    /// <summary>
    /// Why the server takes no commands right now, cut to the length a client is shown, or null where it
    /// takes them.
    /// </summary>
    public static string? Reason(Type policy, ScryPolicyContext context)
    {
        var instance = context.Services.GetService(policy) ??
                       Activator.CreateInstance(policy) ??
                       throw new($"Could not create read-only policy '{policy.Name}'.");
        if (((IReadOnlyPolicy) instance).ReadOnly(context) is not { } reason)
        {
            return null;
        }

        if (reason.Length <= ScryCommandException.MaxMessageLength)
        {
            return reason;
        }

        return string.Concat(reason.AsSpan(0, ScryCommandException.MaxMessageLength), "…");
    }
}
