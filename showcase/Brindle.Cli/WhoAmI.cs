/// <summary>Who the tool is asking as. The first thing to run against a deployment: it proves the address and the sign-in.</summary>
static class WhoAmI
{
    public static async Task<int> Run(ToolSession session, ToolEnvironment environment)
    {
        var who = session.Who;
        var output = environment.Output;
        await output.WriteLineAsync($"{who.Name} ({who.Login})");
        await output.WriteLineAsync($"  {who.Title}");
        if (session.Key is not null)
        {
            await output.WriteLineAsync("  asked for by an agent's key");
        }

        await output.WriteLineAsync($"  at {session.Url}");
        if (session.Node is { } node)
        {
            await output.WriteLineAsync($"  answered by {node}");
        }

        return Tool.Done;
    }
}
