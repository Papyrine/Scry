namespace Brindle.Client;

/// <summary>
/// Whose tab this is, where several people are signed in to one browser. The address says so,
/// <c>?as=priya</c>, and every request the tab makes repeats it. One for the app.
/// </summary>
public sealed class TabCaller
{
    /// <summary>The header a request names its person in. The server reads the same one, and a test holds the two together.</summary>
    public const string Header = "Brindle-As";

    /// <summary>The same in an address: the app's own, and a web socket's, which a browser gives no headers to.</summary>
    public const string Parameter = "as";

    /// <summary>Who that is, or null where the tab is nobody's yet and the browser's own sign-in answers for it.</summary>
    public string? Login { get; set; }

    /// <summary>That path, with whose tab is asking.</summary>
    public string Address(string path)
    {
        if (Login is null)
        {
            return path;
        }

        return Address(path, Login);
    }

    /// <summary>That path, opened as somebody named, whoever this tab is.</summary>
    public static string Address(string path, string login) =>
        $"{path}?{Parameter}={Uri.EscapeDataString(login)}";
}

/// <summary>Says on every request whose tab it is from.</summary>
// begin-snippet: brindleTabCaller
public sealed class TabCallerHandler(TabCaller tab) :
    DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        if (tab.Login is { } login)
        {
            request.Headers.Add(TabCaller.Header, Uri.EscapeDataString(login));
        }

        return base.SendAsync(request, cancel);
    }
}
// end-snippet
