namespace Scry;

/// <summary>
/// The commands the client stopped waiting for while the server was still handling them, in a panel
/// that opens as one goes pending and shows each to its end: how long it has taken, and how it came out.
/// Render it once, beside the router. Shows nothing while there is nothing to show: it renders its
/// stylesheet, and an empty status region for a screen reader to speak what becomes of a command from.
/// </summary>
/// <remarks>
/// A command the server decides within <see cref="ScryClient.CommandWait"/> never appears here — its
/// sender has the outcome in hand. What a command wrote reaches the page through the live queries that
/// read it, not through this panel, which says only what became of the command.
/// </remarks>
public partial class ScryPendingWork :
    IDisposable
{
    bool open;
    int pendingSeen;
    CancelSource? ticking;
    ScryPendingWorkStore? work;
    bool following;
    ElementReference panel;
    ElementReference launcher;

    // Set where the person opened or closed the panel, which takes the button they used off the page,
    // and cleared once the focus has been moved to what replaced it. Not set where the panel opens by
    // itself, since that would take the focus from whatever they were doing.
    bool moveFocus;

    // What the status region says, and how many times it has been told. The second keys the text, so
    // that the same words twice are spoken twice.
    string? announcement;
    int announced;

    // The status each listed command was last announced with.
    Dictionary<Guid, ScryCommandStatus> told = [];

    // What the store listed at its last change. Taken once per change rather than read from the store
    // as the markup draws, which would copy it for every read and could draw a count and rows that
    // disagree. The elapsed times tick without it: each row reads its own.
    IReadOnlyList<ScryPendingCommand> items = [];

    bool Showing => items.Count > 0;

    int PendingCount => items.Count(_ => _.Status == ScryCommandStatus.Pending);

    string LauncherName => $"Work {PendingCount}, show pending work";

    [Inject]
    IServiceProvider Services { get; set; } = null!;

    /// <summary>
    /// The store to list: the client's <see cref="ScryClient.PendingWork"/>. The one registered beside
    /// the client by <c>AddScryClient</c> unless set.
    /// </summary>
    [Parameter]
    public ScryPendingWorkStore? Store { get; set; }

    /// <summary>Whether the panel opens by itself when a command goes pending. On unless set.</summary>
    [Parameter]
    public bool AutoOpen { get; set; } = true;

    /// <summary>
    /// The stylesheet the panel is drawn with, as <see cref="ScryCommandStyles.Href"/>: the package's
    /// own unless set, and null to link none. An app with styles of its own hides
    /// <c>.scry-commands-status</c> from sight, which is there for a screen reader to speak.
    /// </summary>
    [Parameter]
    public string? StylesHref { get; set; } = ScryCommandStyles.DefaultHref;

    /// <summary>
    /// Whether the panel also lists what the caller's command mailbox holds: the commands sent from
    /// another tab or machine, or from this page before it was reloaded, that are still pending or
    /// whose outcome nobody has been told. Off unless set. Follows the mailbox of the client
    /// registered by <c>AddScryClient</c>, as <see cref="ScryClient.FollowMailboxAsync"/> does.
    /// </summary>
    /// <remarks>
    /// Where the server keeps no mailbox, or the caller has no name to keep one under, the panel lists
    /// this client's own commands as it does without this.
    /// </remarks>
    [Parameter]
    public bool Mailbox { get; set; }

    // After the first render, so a page rendered ahead of time on a server opens no connection there.
    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (Mailbox &&
            !following)
        {
            following = true;
            var client = Services.GetService<ScryClient>() ??
                         throw new InvalidOperationException(
                             "ScryPendingWork needs a ScryClient to follow the mailbox of: register the client with AddScryClient, or leave Mailbox off and call FollowMailboxAsync on the client yourself.");
            _ = Follow(client);
        }

        if (!moveFocus)
        {
            return Task.CompletedTask;
        }

        moveFocus = false;
        if (!Showing)
        {
            return Task.CompletedTask;
        }

        return Focus(open ? panel : launcher);
    }

    static async Task Focus(ElementReference element)
    {
        try
        {
            await element.FocusAsync(preventScroll: true);
        }
        catch (JSException)
        {
            // Drawn over before the focus could reach it.
        }
        catch (JSDisconnectedException)
        {
            // The page is gone.
        }
    }

    // A server with no mailbox, or one that will not keep this caller one, leaves the panel as it is
    // without one.
    static async Task Follow(ScryClient client)
    {
        try
        {
            await client.FollowMailboxAsync();
        }
        catch
        {
            // Nothing to list from it.
        }
    }

    protected override void OnParametersSet()
    {
        var next = Store ??
                   Services.GetService<ScryPendingWorkStore>() ??
                   throw new InvalidOperationException(
                       "ScryPendingWork needs a ScryPendingWorkStore: pass the client's PendingWork as its Store, or register the client with AddScryClient, which registers the store beside it.");
        if (ReferenceEquals(next, work))
        {
            return;
        }

        work?.Changed -= OnChanged;
        work = next;
        work.Changed += OnChanged;
        items = work.Items;
        pendingSeen = PendingCount;
        told = items.ToDictionary(_ => _.Id, _ => _.Status);
        Tick();
    }

    // Raised where the command was sent, which in a component is the renderer's own context already;
    // InvokeAsync makes it so wherever it was.
    void OnChanged() =>
        InvokeAsync(() =>
        {
            items = work!.Items;
            var pending = PendingCount;
            if (AutoOpen &&
                pending > pendingSeen)
            {
                open = true;
            }

            pendingSeen = pending;
            Announce();
            Tick();
            StateHasChanged();
        });

    // Says what has changed since the last change: a command gone pending, and how one came out. The
    // elapsed times are left out of it, or they would be spoken every second.
    void Announce()
    {
        var changes = items
            .Where(_ => !told.TryGetValue(_.Id, out var status) || status != _.Status)
            .Select(Outcome)
            .ToList();
        told = items.ToDictionary(_ => _.Id, _ => _.Status);

        if (changes.Count > 0)
        {
            announcement = string.Join(" ", changes);
            announced++;
            return;
        }

        if (!Showing)
        {
            announcement = null;
        }
    }

    static string Outcome(ScryPendingCommand item)
    {
        if (item.Error is null)
        {
            return $"{item.Label}: {Status(item)}.";
        }

        return $"{item.Label}: {Status(item)}. {item.Error}";
    }

    // The elapsed times count up while anything is pending, and the clock stops once nothing is.
    void Tick()
    {
        if (ticking is not null ||
            work is not {PendingCount: > 0})
        {
            return;
        }

        ticking = new();
        _ = Run(ticking);
    }

    async Task Run(CancelSource source)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(source.Token))
            {
                await InvokeAsync(StateHasChanged);
                if (work is not {PendingCount: > 0})
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
        catch (ObjectDisposedException)
        {
            // The renderer went first.
        }
        finally
        {
            if (ReferenceEquals(ticking, source))
            {
                ticking = null;
            }

            source.Dispose();
        }
    }

    void Open()
    {
        open = true;
        moveFocus = true;
    }

    void Close()
    {
        open = false;
        moveFocus = true;
    }

    void OnKey(KeyboardEventArgs pressed)
    {
        if (pressed.Key == "Escape")
        {
            Close();
        }
    }

    void ClearFinished() =>
        work?.ClearFinished();

    static string Status(ScryPendingCommand item) =>
        item.Status switch
        {
            ScryCommandStatus.Pending => "pending",
            ScryCommandStatus.Completed => "done",
            ScryCommandStatus.Failed => "failed",
            _ => "unknown"
        };

    static string Elapsed(ScryPendingCommand item)
    {
        var span = item.Elapsed;
        if (span.TotalMinutes < 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{span.TotalSeconds:0.0}s");
        }

        return $"{(int) span.TotalMinutes}m {span.Seconds}s";
    }

    public void Dispose()
    {
        work?.Changed -= OnChanged;
        ticking?.Cancel();
    }
}
