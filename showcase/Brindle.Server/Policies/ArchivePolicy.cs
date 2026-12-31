/// <summary>
/// Who may read the archive: one rule, asked two ways. A screen asks whether to offer the archive,
/// as the <see cref="ReadArchive"/> capability. A query that asks to read past the filter hiding
/// archived claims is asked the same thing, and refused where the answer is no.
/// </summary>
/// <remarks>
/// The first is advice and the second is the decision. They are one class so that they cannot come
/// to differ: a button shown to someone the server then refuses is a bug, and so is the reverse.
/// </remarks>
// begin-snippet: brindleArchivePolicy
sealed class ArchivePolicy :
    IQueryFilterPolicy,
    ICapabilityPolicy<ReadArchive>
{
    public bool Allow(ScryPolicyContext context) =>
        Refuse(context) is null;

    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        if (caller.ReadsArchive)
        {
            return null;
        }

        return "The archive is open to supervisors, the fraud team and the privacy officer.";
    }
}
// end-snippet
