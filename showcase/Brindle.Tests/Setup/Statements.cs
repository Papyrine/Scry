using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

/// <summary>
/// Every command sent to a database from this process, by the database it was sent to. Heard from
/// the SQL client itself and not from EF, so that what is counted is everything: a query's rows, the
/// read that says whether anything changed, a sign-in key looked up, whoever sent it.
/// </summary>
/// <remarks>
/// Each test server has a database of its own name, which is what lets one listener for the whole
/// process tell one server's commands from the next one's while the tests run side by side.
/// </remarks>
// begin-snippet: brindleStatements
public sealed class Statements :
    IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>
{
    static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> sent = new(StringComparer.OrdinalIgnoreCase);

    static readonly Statements listening = new();

    static int started;

    /// <summary>Starts listening, once, however often it is asked.</summary>
    public static void Listen()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            DiagnosticListener.AllListeners.Subscribe(listening);
        }
    }

    /// <summary>The text of each command sent to that database so far, in order.</summary>
    public static IReadOnlyList<string> To(string database) =>
        sent.TryGetValue(database, out var commands) ? [.. commands] : [];

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "SqlClientDiagnosticListener")
        {
            listener.Subscribe(this);
        }
    }

    public void OnNext(KeyValuePair<string, object?> written)
    {
        if (written.Key != "Microsoft.Data.SqlClient.WriteCommandBefore" ||
            written.Value?.GetType().GetProperty("Command")?.GetValue(written.Value) is not SqlCommand {Connection: { } connection} command)
        {
            return;
        }

        sent.GetOrAdd(connection.Database, _ => new()).Enqueue(command.CommandText);
    }
    // end-snippet

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}
