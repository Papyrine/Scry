using HttpMultipart;
using Microsoft.AspNetCore.Http.Metadata;

namespace Scry;

public static partial class ScryServiceExtensions
{
    /// <summary>
    /// Sends a command, answering with its outcome where it was handled here or finished within the
    /// sync window, and with a stream of receipts where a dispatcher carries it and it did not: pending
    /// at once, then the outcome when it lands.
    /// </summary>
    /// <remarks>
    /// Everything a command can be refused for is decided before the response is committed — malformed,
    /// unknown, denied, its target not there for the caller, one command too many — so each is an
    /// ordinary status with an ordinary body, and nothing is dispatched for any of them.
    /// </remarks>
    static async Task HandleCommand(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        // language=json
        byte[]? body;
        CommandFiles? files = null;
        if (processor.MaxCommandBodyBytes is { } largest &&
            Boundary(context.Request) is { } boundary)
        {
            (body, files) = await ReadCommandWithFiles(context, options, boundary, largest);
        }
        else
        {
            body = await ReadCommand(context, options, processor.MaxCommandBodyBytes is not null);
        }

        // Refused, and answered, by whichever read it.
        if (body is null)
        {
            return;
        }

        CommandRequest request;
        try
        {
            request = ScryJson.DeserializeCommandRequest(body);
        }
        catch (ScryWireException exception)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }

        var drifted = request.Stamp is { } stamp && stamp != processor.SchemaStamp;
        using var ending = CancelSource.CreateLinkedTokenSource(context.RequestAborted);

        // The context is the processor's to resolve, once a transaction the host handles commands in
        // has begun: a session the context is built on has to be open first.
        await using var receipts = new HeldItems<CommandReceipt>(
            processor.SendCommand(request, services, context.Request.Headers, options.Caller(context), files, ending.Token),
            ending);
        await AnswerCommand(context, options, receipts, drifted);
    }

    // A command with no file: its JSON, and nothing else.
    [ReturnSyntax(Syntax.Json)]
    static async Task<byte[]?> ReadCommand(HttpContext context, ScryOptions options, bool takesFiles)
    {
        if (!IsJson(context.Request.ContentType))
        {
            await RefuseMedia(
                context,
                takesFiles
                    ? "A command is sent as application/json, or as multipart/mixed where files follow it."
                    : jsonBodyOnly);
            return null;
        }

        // A declared length over the limit is refused before a byte is read, and one that lies is refused
        // once what arrived passes it.
        if (context.Request.ContentLength > options.MaxCommandBytes ||
            await ReadBoundedBody(context.Request.Body, options.MaxCommandBytes, context.RequestAborted) is not { } body)
        {
            await RefuseCommandSize(context, options);
            return null;
        }

        return body;
    }

    // A command with files: its JSON, read here and held to the limit any command is, and then the files,
    // left where they are for the command's handler to read. So everything a command can be refused for is
    // decided with its files unread.
    static async Task<(byte[]? Body, CommandFiles? Files)> ReadCommandWithFiles(HttpContext context, ScryOptions options, string boundary, long largest)
    {
        // A limit the host put on these endpoints itself is one it meant for them, files and all.
        if (context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize is { } own)
        {
            largest = Math.Min(largest, own);
        }

        if (context.Request.ContentLength > largest)
        {
            await WriteError(
                context,
                StatusCodes.Status413PayloadTooLarge,
                $"A command and its files may be at most {largest} bytes.",
                ScryErrorCode.PayloadTooLarge);
            return default;
        }

        // The web server has a limit of its own for a body, set for bodies that are read whole. This one is
        // not, and is held to what the model could need.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is {IsReadOnly: false} limit)
        {
            limit.MaxRequestBodySize = largest;
        }

        var reader = new MultipartReader(boundary, context.Request.Body, CommandFiles.BufferSize);
        try
        {
            if (await reader.ReadNextSectionAsync(context.RequestAborted) is { } section &&
                IsJson(section.ContentType))
            {
                if (await ReadBoundedBody(section.Body, options.MaxCommandBytes, context.RequestAborted) is { } body)
                {
                    return (body, new(reader));
                }

                await RefuseCommandSize(context, options);
                return default;
            }
        }
        catch (Exception exception)
            when (exception is IOException or InvalidDataException)
        {
            // Answered below, as a body that began some other way is: what was read is not a command.
        }

        await WriteError(
            context,
            StatusCodes.Status400BadRequest,
            "A multipart/mixed body begins with the command, as a part of its own sent as application/json.",
            ScryErrorCode.WireFormat);
        return default;
    }

    // What frames a command with files, or null where the body is anything else: another media type, or
    // one with no boundary that could frame it. Never multipart/form-data, which a page on another site can
    // post with no leave asked; a browser asks before it sends multipart/mixed anywhere but home.
    static string? Boundary(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media) ||
            !media.MediaType.Equals("multipart/mixed", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary);
        if (boundary.Length is 0 or > CommandFiles.MaxBoundaryLength)
        {
            return null;
        }

        return boundary.ToString();
    }

    static Task RefuseCommandSize(HttpContext context, ScryOptions options) =>
        WriteError(
            context,
            StatusCodes.Status413PayloadTooLarge,
            $"A command body may be at most {options.MaxCommandBytes} bytes.",
            ScryErrorCode.PayloadTooLarge);

    /// <summary>
    /// A command already sent, asked for again by its id: its outcome, or — while it is still in flight —
    /// the same stream the command itself was answered with. Only for the caller that sent it.
    /// </summary>
    static async Task HandleReceipt(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        var id = Guid.Parse((string) context.Request.RouteValues["id"]!, CultureInfo.InvariantCulture);
        using var ending = CancelSource.CreateLinkedTokenSource(context.RequestAborted);
        await using var receipts = new HeldItems<CommandReceipt>(
            processor.Receipt(id, services, options.Caller(context), ending.Token),
            ending);
        await AnswerCommand(context, options, receipts, drifted: false);
    }

    /// <summary>The commands this caller may send at all, for a UI to enable its controls by.</summary>
    static Task HandleCapabilities(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        var db = (DbContext) services.GetRequiredService(options.ContextType);
        return WriteCommandJson(context, ScryJson.SerializeToUtf8(processor.Capabilities(db, services, context.Request.Headers, options.Caller(context))));
    }

    /// <summary>
    /// The caller's command mailbox, as a stream: everything the server is keeping for them that is due
    /// to be told, then each change, for as long as the client stays.
    /// </summary>
    /// <remarks>
    /// A caller with no name, and one client too many, are refused before the response is committed,
    /// as a command's refusals are. Every connection starts from the whole mailbox, so there is no
    /// event id to resume from: what is unacknowledged is simply sent again.
    /// </remarks>
    static async Task HandleMailbox(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        using var ending = CancelSource.CreateLinkedTokenSource(context.RequestAborted);
        await using var documents = new HeldItems<CommandMailbox>(
            processor.Mailbox(services, options.Caller(context), ending.Token),
            ending);
        if (!await FirstCommandReceipt(context, documents, drifted: false))
        {
            return;
        }

        Commit(context);
        await WriteEvent(context, ScryLive.Result, id: null, ScryJson.SerializeToUtf8(documents.Current));
        documents.Advance();
        await Hold(
            context,
            options,
            () => documents.Pending,
            async () =>
            {
                try
                {
                    if (!await documents.Pending)
                    {
                        return false;
                    }
                }
                catch (OperationCanceledException)
                    when (context.RequestAborted.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception)
                {
                    // The store, or the audit's sink. The client reads again, from the whole mailbox.
                    await Fail(context, "Reading the command mailbox failed.", ScryErrorCode.ExecutionFailed);
                    return false;
                }

                await WriteEvent(context, ScryLive.Result, id: null, ScryJson.SerializeToUtf8(documents.Current));
                documents.Advance();
                return true;
            });
    }

    /// <summary>
    /// A client saying which outcomes reached it. Answered with nothing: an id that was not the
    /// caller's to acknowledge is passed over without a word, so the answer tells a caller nothing
    /// about commands that are not theirs.
    /// </summary>
    static async Task HandleAcknowledge(HttpContext context)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<ScryOptions>();
        var processor = services.GetRequiredService<ScryProcessor>();

        Advertise(context, processor, options);
        if (!await RequireJson(context))
        {
            return;
        }

        if (context.Request.ContentLength > options.MaxCommandBytes ||
            await ReadBoundedBody(context.Request.Body, options.MaxCommandBytes, context.RequestAborted) is not { } body)
        {
            await WriteError(
                context,
                StatusCodes.Status413PayloadTooLarge,
                $"An acknowledgement may be at most {options.MaxCommandBytes} bytes.",
                ScryErrorCode.PayloadTooLarge);
            return;
        }

        try
        {
            var request = ScryJson.DeserializeAcknowledgement(body);
            await processor.AcknowledgeCommands(request, services, options.Caller(context), context.RequestAborted);
        }
        catch (ScryWireException exception)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ScryErrorCode.WireFormat);
            return;
        }
        catch (ScryValidationException exception)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception));
            return;
        }
        catch (ScryPermissionException exception)
        {
            await WriteError(context, StatusCodes.Status403Forbidden, exception.Message, ScryErrorCode.Forbidden);
            return;
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            // Not acknowledged, so told again: the client loses nothing by this but a repeat.
            await WriteError(context, StatusCodes.Status500InternalServerError, "Acknowledging failed.", ScryErrorCode.ExecutionFailed);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
        context.Response.Headers.CacheControl = "no-store";
    }

    // A final first receipt is a response of its own; a pending one is the first event of a stream that
    // closes after the outcome.
    static async Task AnswerCommand(HttpContext context, ScryOptions options, HeldItems<CommandReceipt> receipts, bool drifted)
    {
        if (!await FirstCommandReceipt(context, receipts, drifted))
        {
            return;
        }

        var first = receipts.Current;
        if (first.Status != CommandStatus.Pending)
        {
            await WriteCommandJson(context, ScryJson.SerializeToUtf8(first));
            return;
        }

        Commit(context);
        await WriteEvent(context, ScryLive.Result, id: null, ScryJson.SerializeToUtf8(first));
        receipts.Advance();
        await Hold(
            context,
            options,
            () => receipts.Pending,
            async () =>
            {
                try
                {
                    if (!await receipts.Pending)
                    {
                        return false;
                    }
                }
                catch (OperationCanceledException)
                    when (context.RequestAborted.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception)
                {
                    await Fail(context, "Command dispatch failed.", ScryErrorCode.ExecutionFailed);
                    return false;
                }

                // The outcome: the stream has said all it will.
                await WriteEvent(context, ScryLive.Result, id: null, ScryJson.SerializeToUtf8(receipts.Current));
                return false;
            });
    }

    // The first receipt, or the status that says why there is not one. True when there is.
    static async Task<bool> FirstCommandReceipt<T>(HttpContext context, HeldItems<T> receipts, bool drifted)
    {
        try
        {
            return await receipts.Pending;
        }
        catch (ScryValidationException exception)
        {
            await WriteError(context, StatusCodes.Status400BadRequest, exception.Message, ErrorCodes.Classify(exception), errors: exception.Errors);
        }
        catch (ScryPermissionException exception)
        {
            await WriteError(context, StatusCodes.Status403Forbidden, exception.Message, ScryErrorCode.Forbidden);
        }
        catch (ScryCommandNotFoundException exception)
        {
            await WriteError(context, StatusCodes.Status404NotFound, exception.Message, ScryErrorCode.NotFound);
        }
        catch (ScryCommandRefusedException exception)
        {
            await WriteError(context, StatusCodes.Status409Conflict, exception.Message, ScryErrorCode.Refused);
        }
        catch (ScryReadOnlyException exception)
        {
            await WriteError(context, StatusCodes.Status409Conflict, exception.Message, ScryErrorCode.ReadOnly);
        }
        catch (ScryCommandLimitException exception)
        {
            // Nothing ran, so the same command is safe to send again — soon, since a command in flight
            // finishes in the time it takes to handle one, unlike a live query that holds its place.
            context.Response.Headers.RetryAfter = "1";
            await WriteError(
                context,
                exception.PerCaller ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable,
                exception.Message,
                ScryErrorCode.CommandLimit);
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            // Nobody is left to answer.
        }
        catch (Exception)
        {
            await WriteError(context, StatusCodes.Status500InternalServerError, "Command dispatch failed.", ErrorCodes.Failed(drifted));
        }

        return false;
    }

    // Reads a body up to the limit and no further, answering null where it runs past it — a declared
    // length is a claim, and a chunked body declares none.
    static async Task<byte[]?> ReadBoundedBody(Stream body, int limit, Cancel cancel)
    {
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            int read;
            while ((read = await body.ReadAsync(chunk, cancel)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return buffer.ToArray();
    }

    // A receipt or a caller's capabilities: shaped by who asked, so never kept.
    static Task WriteCommandJson(HttpContext context, byte[] json)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json";
        response.Headers.CacheControl = "no-store";
        return response.Body.WriteAsync(json, context.RequestAborted).AsTask();
    }
}
