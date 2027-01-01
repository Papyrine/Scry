namespace Brindle.Server;

/// <summary>
/// A wait a caller asks for before their command is run, so that somebody can watch what the app
/// does while work is slow. <b>A demonstration's switch</b>: a request that can ask to be held is one
/// that ties a server up, so a host does this in Development or where <c>Brindle:Lens:Delay</c> is
/// set, and anywhere else the header means nothing.
/// </summary>
/// <remarks>
/// The wait is where the slow part would be. A command handled in its request is held before Scry
/// sees it, outside the transaction the command runs in. One carried to the worker is checked,
/// accepted and queued at once, as it would be, and the worker waits before handling it: so it is
/// pending for as long, and is listed in every window its sender has open.
/// </remarks>
public static class DelayedCommands
{
    /// <summary>
    /// The seconds a command is asked to wait. On the answer that lists who can sign in, it says
    /// that this host will.
    /// </summary>
    public const string Header = "Brindle-Delay";

    public const string Setting = "Brindle:Lens:Delay";

    /// <summary>
    /// The most a command waits, whatever it asked for. Well inside the minute Wolverine gives a
    /// handler, which the wait is taken out of.
    /// </summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    // By the names a request sends them under. The worker's are the ones BrindleCommands hands to
    // Wolverine, and a test sends each of them.
    static readonly HashSet<string> carried = new(StringComparer.Ordinal)
    {
        Name<IssuePayment>(),
        Name<ScreenClaim>(),
        Name<MoveCaseload>()
    };

    /// <summary>Whether this host holds a command that asks to be held.</summary>
    public static bool Offered(IConfiguration configuration, IHostEnvironment environment) =>
        configuration.GetValue(Setting, environment.IsDevelopment());

    // begin-snippet: brindleDelayInRequest
    /// <summary>
    /// Holds a command that is handled in its request. Put after authorization, so that nobody who
    /// has not signed in can have a request held.
    /// </summary>
    public static void UseDelayedCommands(this WebApplication app, string route)
    {
        if (!Offered(app.Configuration, app.Environment))
        {
            return;
        }

        var path = new PathString($"{route}/command");
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (HttpMethods.IsPost(request.Method) &&
                request.Path == path &&
                Asked(request) is { } delay &&
                !await IsCarried(request, context.RequestAborted))
            {
                try
                {
                    await Task.Delay(delay, context.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    // The caller left while it was held, and it never ran.
                    return;
                }
            }

            await next(context);
        });
    }
    // end-snippet

    // begin-snippet: brindleDelayOnTheQueue
    /// <summary>
    /// Has a command that is carried to the worker wait there: the host that sends it writes the wait
    /// on the message, and the host that handles it waits that long first.
    /// </summary>
    internal static void DelayCommands(this WolverineOptions options)
    {
        options.MetadataRules.Add(new DelayRule());
        options.Policies.AddMiddleware(
            typeof(DelayMiddleware),
            _ => _.MessageType.GetCustomAttribute<CommandAttribute>() is not null);
    }
    // end-snippet

    /// <summary>What a request asks for, held to the most it may have, or null where it asks for nothing.</summary>
    internal static TimeSpan? Asked(HttpRequest request) =>
        Read(request.Headers[Header]);

    /// <summary>The same, of what a header says: whole seconds, and nothing where it is anything else.</summary>
    public static TimeSpan? Read(string? seconds)
    {
        if (!int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var asked) ||
            asked == 0)
        {
            return null;
        }

        return TimeSpan.FromSeconds(Math.Min(asked, Longest.TotalSeconds));
    }

    // The name is in the body, which is read here and left to be read again.
    static async Task<bool> IsCarried(HttpRequest request, Cancel cancel)
    {
        request.EnableBuffering();
        try
        {
            var command = await JsonSerializer.DeserializeAsync<CommandRequest>(request.Body, ScryJson.Options, cancel);
            return command is not null &&
                   carried.Contains(command.Command);
        }
        catch (JsonException)
        {
            // Not a command. Scry says so once it has it.
            return false;
        }
        finally
        {
            request.Body.Position = 0;
        }
    }

    static string Name<TCommand>()
    {
        var type = typeof(TCommand);
        if (type.GetCustomAttribute<CommandAttribute>()?.Name is {Length: > 0} name)
        {
            return name;
        }

        return type.Name;
    }
}

/// <summary>Writes the wait a request asks for on the message its command is sent as.</summary>
sealed class DelayRule :
    IEnvelopeRule
{
    // A dispatcher sends in the request that sent the command, and every accessor reads the one
    // request in progress, so this one need not be the container's.
    readonly HttpContextAccessor http = new();

    public void Modify(Envelope envelope)
    {
        if (http.HttpContext is { } context &&
            DelayedCommands.Asked(context.Request) is { } delay)
        {
            envelope.Headers[DelayedCommands.Header] = delay.TotalSeconds.ToString(CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>Waits before a command's handler is run, where its message says to.</summary>
/// <remarks>Public because the code Wolverine writes around a handler calls it.</remarks>
public static class DelayMiddleware
{
    public static async Task BeforeAsync(Envelope envelope, Cancel cancel)
    {
        // Once, and not again each time the handler is retried.
        if (envelope.Attempts <= 1 &&
            envelope.Headers.TryGetValue(DelayedCommands.Header, out var seconds) &&
            DelayedCommands.Read(seconds) is { } delay)
        {
            await Task.Delay(delay, cancel);
        }
    }
}
