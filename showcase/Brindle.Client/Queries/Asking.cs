using Scry;
using Scry.Linq;

namespace Brindle.Client;

/// <summary>
/// A batch in which every query says which part of a page it is for. It is a batch and nothing
/// more to the server: the names stay in this process, where the Lens reads them to say which
/// query filled which part of the screen.
/// </summary>
// begin-snippet: brindleAsking
public sealed class Asking(ScryClient client)
{
    readonly ScryBatch batch = client.Batch();
    readonly List<string> parts = [];

    /// <summary>
    /// Puts a query in the batch, for that part of the page. Whatever terminal follows hands back
    /// a task and sends nothing.
    /// </summary>
    public IQueryable<T> For<T>(string part, IQueryable<T> rows)
    {
        parts.Add(part);
        return rows.InBatch(batch);
    }

    /// <summary>One request, carrying every query put in so far.</summary>
    public async Task SendAsync(Cancel cancel = default)
    {
        using (Purpose.Of(parts))
        {
            await batch.SendAsync(cancel);
        }
    }
}
// end-snippet

/// <summary>
/// What the request being sent is for, as far down as the handlers under the client. Nothing here
/// is sent: a handler that wants to know reads it, and one that does not never sees it.
/// </summary>
public static class Purpose
{
    static readonly AsyncLocal<IReadOnlyList<string>?> current = new();

    /// <summary>The part each query of the request being sent is for, in the order they were put in.</summary>
    public static IReadOnlyList<string>? Parts => current.Value;

    /// <summary>Names the part a single query is for, until the result is disposed.</summary>
    public static IDisposable Of(string part) =>
        Of([part]);

    public static IDisposable Of(IReadOnlyList<string> parts)
    {
        var before = current.Value;
        current.Value = [.. parts];
        return new Restore(before);
    }

    sealed class Restore(IReadOnlyList<string>? before) :
        IDisposable
    {
        public void Dispose() =>
            current.Value = before;
    }
}
