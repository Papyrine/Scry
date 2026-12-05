/// <summary>
/// What reading a targeted command's row found: no row the caller may read (<see cref="Found"/> false),
/// a row it may send the command against, or a row it may read and may not send it against — with the
/// reason, which only a policy that says why gives.
/// </summary>
readonly record struct CommandTarget(bool Found, string? Reason)
{
    public static CommandTarget NotFound { get; } = new(false, null);

    public static CommandTarget Allowed { get; } = new(true, null);
}
