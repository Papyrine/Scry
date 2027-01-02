namespace Brindle.Web.Claims;

public partial class DocumentsPanel
{
    // The file being fetched, and what went wrong with the last one.
    int? opening;
    string? fileError;

    // The photo just closed. The focus goes back to the button that opened it, once it is drawn closed.
    DocumentRow? closed;

    [Inject]
    public required IJSRuntime Script { get; set; }

    [Parameter, EditorRequired]
    public required IReadOnlyList<DocumentRow> Documents { get; set; }

    /// <summary>
    /// The photo being looked at. Kept by the page, since turning the Lens on or off draws this
    /// panel afresh and the photo should still be there.
    /// </summary>
    [Parameter]
    public ShownFile? Shown { get; set; }

    [Parameter]
    public EventCallback<ShownFile?> ShownChanged { get; set; }

    // What the button at the end of a row does: a photo is looked at here, and anything else is saved.
    Task Open(DocumentRow document)
    {
        if (document.Kind == DocumentKind.Photo)
        {
            return Fetch(document, Show);
        }

        return Fetch(document, Save);
    }

    // begin-snippet: brindleOpenDocument
    // The list said what the file is and carried a handle to it. This is the first time its bytes
    // are asked for, by this row's key, and the server decides again whether this caller is handed
    // them: the handle is no permission, and the answer may have changed since the list was read.
    async Task Fetch(DocumentRow document, Func<DocumentRow, byte[], Task> use)
    {
        if (opening is not null)
        {
            return;
        }

        opening = document.Id;
        fileError = null;
        try
        {
            await using var stream = await document.File.OpenAsync();
            if (stream is null)
            {
                fileError = $"{document.FileName} has nothing in it.";
                return;
            }

            var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            await use(document, buffer.ToArray());
        }
        catch (ScryRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // Refused, removed and never there are one answer, so the page cannot say which.
            fileError = $"{document.FileName} is not available to you.";
        }
        finally
        {
            opening = null;
        }
    }
    // end-snippet

    Task Show(DocumentRow document, byte[] bytes) =>
        ShownChanged.InvokeAsync(new(document, bytes));

    async Task Save(DocumentRow document, byte[] bytes)
    {
        using var reference = new DotNetStreamReference(new MemoryStream(bytes));
        try
        {
            await Script.InvokeVoidAsync("brindle.save", document.FileName, document.ContentType, reference);
        }
        catch (JSException)
        {
            fileError = $"{document.FileName} could not be saved.";
        }
    }

    Task Close()
    {
        closed = Shown?.Document;
        return ShownChanged.InvokeAsync(null);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (closed is null ||
            Shown is not null)
        {
            return;
        }

        var document = closed;
        closed = null;
        await Script.Recover($"#{FileId(document)}");
    }

    static string FileId(DocumentRow document) =>
        $"file-{document.Id.ToString(CultureInfo.InvariantCulture)}";

    // A picture small enough to be written into the page. The content policy allows an image from
    // a data address and nothing else from one.
    static string Picture(string contentType, byte[] bytes) =>
        $"data:{contentType};base64,{Convert.ToBase64String(bytes)}";
}
