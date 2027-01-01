using System.Reflection;

namespace Brindle.Web.Layout;

/// <summary>
/// What the app is and what it costs the browser it is in, at the foot of the rail: its version, the
/// memory it holds and what it took to download.
/// </summary>
public partial class AppFigures :
    IDisposable
{
    static readonly string version = ReadVersion();

    string? memory;
    string? payload;
    PeriodicTimer? poll;

    [Inject]
    public required IJSRuntime Script { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    protected override void OnInitialized() =>
        poll = new(TimeSpan.FromSeconds(2), Clock);

    // After the first render, since the script waits for the page to have finished loading.
    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            _ = Follow(poll!);
        }
    }

    // The download is over by now and is added up once. What is held rises and falls with the work,
    // so it is read again for as long as the rail is there, and redrawn only where it reads differently.
    async Task Follow(PeriodicTimer timer)
    {
        payload = await ReadPayload();
        memory = await ReadMemory();
        StateHasChanged();

        while (await timer.WaitForNextTickAsync())
        {
            var read = await ReadMemory();
            if (read != memory)
            {
                memory = read;
                StateHasChanged();
            }
        }
    }

    // Either is left out where the browser does not say: it answers nought, or it kept an older script
    // than the app it is running and has no such function.
    async Task<string?> ReadPayload()
    {
        try
        {
            var size = await Script.InvokeAsync<Payload>("brindle.payload");
            return size.Zipped == 0 ? null : $"{Format.Size(size.Zipped)} zipped · {Format.Size(size.Unzipped)} unzipped";
        }
        catch (JSException)
        {
            return null;
        }
    }

    async Task<string?> ReadMemory()
    {
        try
        {
            var most = await Script.InvokeAsync<long>("brindle.memory");
            return most == 0 ? null : $"{Format.Size(GC.GetTotalMemory(false))} RAM ({Format.Size(most)} peak)";
        }
        catch (JSException)
        {
            return null;
        }
    }

    // As the loading screen writes it: v1.2.3+abc1234, of a commit the build writes out in full.
    static string ReadVersion()
    {
        var written = typeof(AppFigures).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var end = written.IndexOf('+') + 8;
        return end > 7 && end < written.Length ? $"v{written[..end]}" : $"v{written}";
    }

    /// <summary>Disposing the timer ends the reading: a wait on it answers that there is no next tick.</summary>
    public void Dispose() =>
        poll?.Dispose();

    /// <summary>Bytes, compressed as they were sent and unpacked as they are used.</summary>
    public readonly record struct Payload(long Zipped, long Unzipped);
}
