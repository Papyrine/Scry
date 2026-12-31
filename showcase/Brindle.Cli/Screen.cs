/// <summary>
/// Sends a claim for fraud screening: a command the API checks and hands to the worker. The tool
/// asks first whether this caller may, on this claim, and says why not where they may not.
/// </summary>
static class Screen
{
    sealed record Found(int Id, string Summary, bool May, string? WhyNot);

    public static async Task<int> Run(ToolSession session, Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var number = arguments.Bare(0);
        var query = session.Query;
        var output = environment.Output;

        // begin-snippet: brindleCliScreen
        // The claim by the number a person knows it by, with whether this caller may send the
        // command for this row and the server's reason where not. One query: the capability is a
        // member like any other, decided by the same policy that would refuse the command.
        var claim = await query
            .Claim
            .Where(_ => _.Number == number)
            .Select(_ => new Found(_.Id, _.Summary, _.CanScreenClaim, _.WhyNotScreenClaim))
            .FirstOrDefaultAsync(cancel);
        if (claim is null)
        {
            // Not there, and there but not this caller's to read, are one answer.
            throw new ToolException($"There is no claim {number} that {session.Who.Name} may read.");
        }

        if (!claim.May)
        {
            throw new ToolException($"{number} cannot be screened: {claim.WhyNot ?? "that is not this caller's to ask for."}");
        }

        if (arguments.Has("no-wait"))
        {
            // No time at all for the worker: the answer is that it was accepted.
            session.Scry.CommandWait = TimeSpan.Zero;
        }

        var outcome = await query.Commands.ScreenClaim(new() {Id = claim.Id}, cancel);
        if (outcome.Status == ScryCommandStatus.Pending)
        {
            if (arguments.Has("no-wait"))
            {
                await output.WriteLineAsync($"Accepted: {number}, {claim.Summary}", cancel);
                await output.WriteLineAsync("The worker has it. 'brindle mailbox' says how it ended.", cancel);
                return Tool.Done;
            }

            await environment.Error.WriteLineAsync("Accepted, and with the worker.", cancel);

            // The same outcome, whenever it comes. It never faults: a failure is a status.
            outcome = await outcome.Completion.WaitAsync(cancel);
        }
        // end-snippet

        if (outcome.Status != ScryCommandStatus.Completed)
        {
            throw new ToolException($"{number} was not screened: {outcome.Error ?? outcome.Status.ToString()}");
        }

        // What it came to, which is masked from everyone but the fraud desk.
        var score = await query
            .Claim
            .Where(_ => _.Id == claim.Id)
            .Select(_ => new {_.FraudScore})
            .FirstOrDefaultAsync(cancel);
        await output.WriteLineAsync($"Screened: {number}, {claim.Summary}", cancel);
        await output.WriteLineAsync(
            score?.FraudScore is not { } shown
                ? "The score is not shown to this caller."
                : $"Fraud score {shown.ToString(CultureInfo.InvariantCulture)} of 100.",
            cancel);
        return Tool.Done;
    }
}
