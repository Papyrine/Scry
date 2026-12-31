namespace Scry;

/// <summary>
/// A <see cref="ScryClient"/> whose queries travel over a SignalR hub connection rather than HTTP. The
/// server half is <c>MapScryHub</c>, from Scry.Server.SignalR.
/// </summary>
public static class ScrySignalRClient
{
    // begin-snippet: signalRClient
    /// <summary>
    /// Creates a client over <paramref name="connection"/>. Everything written against a
    /// <see cref="ScryClient"/> works unchanged — the terminals, streaming, batching, live queries,
    /// commands — and every live query and pending command shares the one connection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The connection is the caller's: to build, to start, to configure with
    /// <c>WithAutomaticReconnect</c>, and to dispose. While it is down a query fails as any call on a
    /// closed connection does, and a live query asks again under <see cref="ScryClient.Reconnect"/>
    /// until it is back.
    /// </para>
    /// <para>
    /// Per-query headers are HTTP's, so a query carrying them is refused here as it is over any
    /// transport other than <see cref="ScryClient.ForHttp"/>. A hub client cannot open attachments: an
    /// attachment handle it returns throws <see cref="NotSupportedException"/> when opened, so send a query
    /// whose attachments are needed through a client from <see cref="ScryClient.ForHttp"/>.
    /// </para>
    /// </remarks>
    public static ScryClient Create(HubConnection connection) =>
        new(
            (request, cancel) => Query(connection, request, cancel),
            (request, cancel) => Rows(connection, request, cancel),
            (request, cancel) => Batch(connection, request, cancel),
            (request, cancel) => Answers(connection, request, cancel),
            (request, cancel) => Receipts(connection, ScryHubProtocol.Command, ScryJson.Serialize(request), cancel),
            (id, cancel) => Receipts(connection, ScryHubProtocol.Receipt, id.ToString("D"), cancel),
            cancel => Capabilities(connection, cancel),
            _ => Mailbox(connection, _),
            (acknowledgement, cancel) => Acknowledge(connection, acknowledgement, cancel));
    // end-snippet

    // A command's receipts, or one it was sent before asked for again by its id. The client asks for a
    // pending one again whenever this ends before its outcome — including while the connection is
    // down, which is said as the connection failure it is rather than as a mistake in the call, so that
    // it is asked again once the connection is back rather than given up on.
    static async IAsyncEnumerable<CommandReceipt> Receipts(
        HubConnection connection,
        string method,
        [Syntax(Syntax.Any)] string argument,
        [EnumeratorCancellation] Cancel cancel)
    {
        using var stopping = CancelSource.CreateLinkedTokenSource(cancel);
        try
        {
            await using var receipts = connection
                .StreamAsync<string>(method, argument, stopping.Token)
                .GetAsyncEnumerator(stopping.Token);
            while (await Next(connection, receipts))
            {
                yield return ScryJson.DeserializeReceipt(Answer(receipts.Current));
            }
        }
        finally
        {
            await Stop(stopping);
        }
    }

    // The caller's mailbox. Ended or refused, it is the client's to ask for again, as a receipt's
    // stream is.
    static async IAsyncEnumerable<CommandMailbox> Mailbox(HubConnection connection, [EnumeratorCancellation] Cancel cancel)
    {
        using var stopping = CancelSource.CreateLinkedTokenSource(cancel);
        try
        {
            await using var documents = connection
                .StreamAsync<string>(ScryHubProtocol.Mailbox, stopping.Token)
                .GetAsyncEnumerator(stopping.Token);
            while (await Next(connection, documents))
            {
                yield return ScryJson.DeserializeMailbox(Answer(documents.Current));
            }
        }
        finally
        {
            await Stop(stopping);
        }
    }

    // Answered with nothing, or with the marker that says why not.
    static async Task Acknowledge(HubConnection connection, CommandAcknowledgement acknowledgement, Cancel cancel)
    {
        if (await connection.InvokeAsync<string?>(ScryHubProtocol.Acknowledge, ScryJson.Serialize(acknowledgement), cancel) is { } refused)
        {
            Answer(refused);
        }
    }

    static async Task<CommandCapabilities> Capabilities(HubConnection connection, Cancel cancel)
    {
        var answer = await connection.InvokeAsync<string>(ScryHubProtocol.Capabilities, cancel);
        return ScryJson.DeserializeCapabilities(Answer(answer));
    }

    static async Task<QueryResponse> Query(HubConnection connection, QueryRequest request, Cancel cancel)
    {
        var answer = await connection.InvokeAsync<string>(ScryHubProtocol.Query, ScryJson.Serialize(request), cancel);
        return ScryJson.DeserializeResponse((ReadOnlyMemory<byte>)Answer(answer));
    }

    static async Task<QueryBatchResponse> Batch(HubConnection connection, QueryBatchRequest request, Cancel cancel)
    {
        var answer = await connection.InvokeAsync<string>(ScryHubProtocol.Batch, ScryJson.Serialize(request), cancel);
        return ScryJson.DeserializeBatchResponse((ReadOnlyMemory<byte>)Answer(answer));
    }

    // The lines the stream endpoint writes, markers included, handed to the client as they are: it
    // reads them with the reader it reads them with over HTTP, which is what records the opening
    // marker's stamp, carries its enum aliases to every row, and requires the closing one. Consumed
    // here instead, the markers' stamp and aliases went nowhere, and a drifted client's rows threw.
    static async IAsyncEnumerable<string> Rows(
        HubConnection connection,
        QueryRequest request,
        [EnumeratorCancellation] Cancel cancel)
    {
        using var stopping = CancelSource.CreateLinkedTokenSource(cancel);
        try
        {
            var lines = connection.StreamAsync<string>(ScryHubProtocol.Stream, ScryJson.Serialize(request), stopping.Token);
            await foreach (var line in lines)
            {
                yield return line;
            }
        }
        finally
        {
            await Stop(stopping);
        }
    }

    // A sequence that ends is asked for again by the client, and one that throws ends the live query
    // unless the failure is one a later attempt could get past — which is decided from the exception,
    // and so from the code the hub put on its marker. A connection that dropped is one: the client
    // asks again at once, while the connection is still coming back, and is refused for it.
    static async IAsyncEnumerable<QueryResponse> Answers(
        HubConnection connection,
        QueryRequest request,
        [EnumeratorCancellation] Cancel cancel)
    {
        using var stopping = CancelSource.CreateLinkedTokenSource(cancel);
        try
        {
            await using var answers = connection
                .StreamAsync<string>(ScryHubProtocol.Subscribe, ScryJson.Serialize(request), stopping.Token)
                .GetAsyncEnumerator(stopping.Token);
            while (await Next(connection, answers))
            {
                yield return ScryJson.DeserializeResponse((ReadOnlyMemory<byte>)Answer(answers.Current));
            }
        }
        finally
        {
            await Stop(stopping);
        }
    }

    // The next item of a stream the client asks for again when it ends. What a stream throws when its
    // connection goes is whatever ended the connection, so each of those is said as the connection
    // failure it is, which is what the client asks again past, rather than given up on. Given up on, a
    // live query heard nothing more for as long as the page was open, though SignalR had connected again.
    static async ValueTask<bool> Next<T>(HubConnection connection, IAsyncEnumerator<T> enumerator)
    {
        try
        {
            return await enumerator.MoveNextAsync();
        }
        // Asked while there is no connection, which SignalR refuses as a mistake in the call.
        catch (InvalidOperationException exception) when (connection.State != HubConnectionState.Connected)
        {
            throw new IOException("The hub connection is not connected.", exception);
        }
        // Cut, with nothing said: the network failed, or the server died.
        catch (WebSocketException exception)
        {
            throw new IOException("The hub connection was cut.", exception);
        }
        // Closed by the server with an error, as it closes one it has heard nothing from.
        catch (HubException exception) when (exception.Message.StartsWith(closedByServer, StringComparison.Ordinal))
        {
            throw new IOException("The server closed the hub connection.", exception);
        }
    }

    // How SignalR begins the message of the exception it ends a connection's streams with when the
    // server closed it. The type is the one a call the hub refused throws, which must stay a refusal,
    // and the connection still says it is connected when the stream throws, so the words are all there
    // is to tell the two by. ALiveQueryOutlivesAConnectionTheServerClosed fails if they change.
    const string closedByServer = "The server closed the connection with the following error:";

    // A hub connection stops the server's stream when the token it was given is cancelled, and not
    // when the enumerator is disposed. Left to disposal alone, a consumer that walked away from an
    // await foreach would leave the server running the query for a caller that had gone — and, for a
    // live query, holding one of the places the server allows. So the token is this method's own, and
    // leaving the method by any road cancels it.
    static Task Stop(CancelSource stopping) =>
        stopping.CancelAsync();

    // The bytes of an answer, or the exception for the failure it turned out to be.
    [return: Json]
    static byte[] Answer(string answer)
    {
        // language=json
        var bytes = Encoding.UTF8.GetBytes(answer);
        if (ScryJson.IsMarker(bytes))
        {
            ThrowIfFailure(ScryJson.DeserializeMarker(bytes));
        }

        return bytes;
    }

    // Surfaced as the same failure answered with a status would have been, so that what catches a
    // rejection or a denial over HTTP catches it here.
    static void ThrowIfFailure(ScryStreamMarker marker)
    {
        if (marker.Kind != ScryStream.Error)
        {
            return;
        }

        throw ResponseFailure.Read(
            ScryJson.SerializeToUtf8(
                new ScryError(marker.Error ?? "The server gave no reason.")
                {
                    Code = marker.Code ?? ScryErrorCode.Unknown,
                    Errors = marker.Errors
                }));
    }
}
