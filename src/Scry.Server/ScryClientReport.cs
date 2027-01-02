namespace Scry;

/// <summary>
/// What today's model and options mean for the client versions in a <see cref="ScryClientUsage"/>. See
/// <see cref="ScryProcessor.CheckClients"/>.
/// </summary>
/// <remarks>
/// <see cref="ToString"/> is the report as text, the same for the same usage and model, for a test to
/// compare with the one that was last reviewed.
/// </remarks>
public sealed class ScryClientReport
{
    internal ScryClientReport(
        IReadOnlyList<string> clients,
        IReadOnlyList<string> incomplete,
        IReadOnlyList<ScryClientFinding> breaks,
        IReadOnlyList<ScryClientFinding> risks,
        IReadOnlyList<ScryClientFinding> inUse,
        IReadOnlyList<string> notInUse)
    {
        Clients = clients;
        Incomplete = incomplete;
        Breaks = breaks;
        Risks = risks;
        InUse = inUse;
        NotInUse = notInUse;
    }

    /// <summary>The client versions checked.</summary>
    public IReadOnlyList<string> Clients { get; }

    /// <summary>
    /// Those of <see cref="Clients"/> that sent something which was not kept, because a limit had been
    /// reached. What is not reported of one is not known to be fine.
    /// </summary>
    public IReadOnlyList<string> Incomplete { get; }

    /// <summary>What this server would refuse, each with the message its client would be given.</summary>
    public IReadOnlyList<ScryClientFinding> Breaks { get; }

    /// <summary>What this server would answer and its client may misread.</summary>
    public IReadOnlyList<ScryClientFinding> Risks { get; }

    /// <summary>The previous names, and the members marked <c>[Obsolete]</c>, that a client still asks for.</summary>
    public IReadOnlyList<ScryClientFinding> InUse { get; }

    /// <summary>
    /// The previous names, and the members marked <c>[Obsolete]</c>, that no client was seen to ask for.
    /// Empty where any client is incomplete, since then it is not known.
    /// </summary>
    public IReadOnlyList<string> NotInUse { get; }

    /// <summary>The report as text.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        Line(text, "clients");
        foreach (var client in Clients)
        {
            Line(text, Incomplete.Contains(client) ? $"  {client}, incomplete" : $"  {client}");
        }

        Section(text, "breaks", Breaks);
        Section(text, "risks", Risks);
        Section(text, "in use", InUse);

        Line(text, "not in use");
        foreach (var name in NotInUse)
        {
            Line(text, $"  {name}");
        }

        if (Incomplete.Count > 0)
        {
            Line(text, "  not known, since a client is incomplete");
        }

        return text.ToString();
    }

    void Section(StringBuilder text, string heading, IReadOnlyList<ScryClientFinding> findings)
    {
        Line(text, heading);
        foreach (var client in Clients)
        {
            var found = findings.Where(_ => _.Client == client).ToList();
            if (found.Count == 0)
            {
                continue;
            }

            Line(text, $"  {client}");
            foreach (var finding in found)
            {
                Line(text, $"    {finding.Message}");
            }
        }
    }

    // One line ending on every machine, as the file has.
    static void Line(StringBuilder text, string line) =>
        text.Append(line).Append('\n');
}
