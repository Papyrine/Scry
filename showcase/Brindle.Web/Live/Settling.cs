namespace Brindle.Web.Live;

/// <summary>
/// Asking again after a change this window was told of, until the answer has the change in it.
/// </summary>
/// <remarks>
/// A node keeps what it last read of the freeze for a second, and the gateway may send any request
/// to either node. So the first answer after a change may be from before it, and a change is told
/// once: a page that took that answer would show it until something else happened.
/// </remarks>
static class Settling
{
    // Three seconds in all, for an answer that is behind for one. Then what was last read stands: a
    // freeze that ended while its start was being asked about never will agree, and the telling of
    // its end is next.
    const int attempts = 10;

    static readonly TimeSpan pause = TimeSpan.FromMilliseconds(300);

    /// <param name="ask">Asks, and says whether that is the end of it.</param>
    public static async Task Until(Func<Task<bool>> ask)
    {
        for (var attempt = 1; !await ask() && attempt < attempts; attempt++)
        {
            await Task.Delay(pause);
        }
    }
}
