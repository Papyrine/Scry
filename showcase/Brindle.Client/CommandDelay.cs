namespace Brindle.Client;

/// <summary>
/// How long this client asks for each command it sends to be held before it is run. Nothing, unless
/// somebody is watching what the app does while work is slow. One for the app.
/// </summary>
public sealed class CommandDelay
{
    /// <summary>
    /// The header a command asks in, in seconds, and a server that will hold one says so in. The
    /// server reads the same one, and a test holds the two together.
    /// </summary>
    public const string Header = "Brindle-Delay";

    public int Seconds { get; set; }
}

/// <summary>Asks for each command to be held, while somebody wants them to be.</summary>
// begin-snippet: brindleCommandDelay
public sealed class CommandDelayHandler(CommandDelay delay) :
    DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        // The command itself, and neither what is asked about one later nor any query.
        if (delay.Seconds > 0 &&
            request.Method == HttpMethod.Post &&
            request.RequestUri!.AbsolutePath == $"{Routes.Query}/command")
        {
            request.Headers.Add(CommandDelay.Header, delay.Seconds.ToString(CultureInfo.InvariantCulture));
        }

        return base.SendAsync(request, cancel);
    }
}
// end-snippet
