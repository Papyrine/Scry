using System.Net;

namespace Brindle.Web.Pages;

public partial class ClaimPage
{
    static readonly Feature[] claimFeatures =
    [
        Features.TypedQueries,
        Features.Projections,
        Features.RowPolicies,
        Features.Masks,
        Features.Batching,
        Features.QueryFilters
    ];

    static readonly Feature[] customerFeatures =
    [
        Features.Batching,
        Features.Joins,
        Features.RowPolicies,
        Features.Masks
    ];

    static readonly Feature[] partFeatures =
    [
        Features.Batching,
        Features.RowPolicies
    ];

    static readonly Feature[] documentFeatures =
    [
        Features.Batching,
        Features.RowPolicies,
        Features.BinaryTransfer,
        Features.Attachments
    ];

    static readonly Feature[] peopleFeatures =
    [
        Features.Batching,
        Features.DerivedTypes,
        Features.RowPolicies
    ];

    [Parameter]
    public int Id { get; set; }

    [Inject]
    public required ScryClient Client { get; set; }

    [Inject]
    public required ScryQuery Query { get; set; }

    [Inject]
    public required SessionState Session { get; set; }

    [Inject]
    public required TimeProvider Clock { get; set; }

    [Inject]
    public required IJSRuntime Script { get; set; }

    ClaimFile? file;
    bool loaded;
    string? error;
    DateTimeOffset now;

    // The photo being looked at, the file being fetched, and what went wrong with the last one.
    Shown? shown;
    int? opening;
    string? fileError;

    string Kind => Session.Current?.Kind ?? "";

    bool Staff => Session.Current?.IsStaff == true;

    string Title => file?.Claim.Number ?? "Claim";

    string Back =>
        Kind switch
        {
            "Supplier" => "Your jobs",
            "Policyholder" => "Your claims",
            _ => "Workboard"
        };

    // begin-snippet: brindleClaimParts
    // What this caller's page has room for. It decides what is asked, and nothing about what is
    // answered: a customer who asked for the notes would be sent none.
    ClaimParts Parts =>
        Kind switch
        {
            "Supplier" => ClaimParts.Documents | ClaimParts.Jobs,
            "Policyholder" => ClaimParts.Documents | ClaimParts.Payments | ClaimParts.Jobs,
            _ => ClaimParts.All
        };
    // end-snippet

    int People => file is null ? 0 : file.ThirdParties.Count + file.Witnesses.Count + file.Claimants.Count;

    bool Asked(ClaimParts part) => Parts.HasFlag(part);

    // begin-snippet: brindleClaimPage
    protected override async Task OnParametersSetAsync()
    {
        now = Clock.GetUtcNow();
        loaded = false;
        file = null;
        error = null;
        shown = null;
        fileError = null;
        try
        {
            // The whole page, in one request. A caller who may read the archive asks past the
            // filter that hides an archived claim, so a link to one opens it.
            file = await Client.ReadClaimFile(Query, Id, Parts, Query.Commands.CanReadArchive);
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
        {
            error = Format.Failure(exception);
        }

        loaded = true;
    }
    // end-snippet

    // begin-snippet: brindleOpenDocument
    // The list said what the file is and carried a handle to it. This is the first time its bytes
    // are asked for, by this row's key, and the server decides again whether this caller is handed
    // them: the handle is no permission, and the answer may have changed since the list was read.
    async Task Open(DocumentRow document)
    {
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
            var bytes = buffer.ToArray();
            if (document.Kind == DocumentKind.Photo)
            {
                shown = new(document, bytes);
            }
            else
            {
                await Save(document, bytes);
            }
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

    void Close() => shown = null;

    // A picture small enough to be written into the page. The content policy allows an image from
    // a data address and nothing else from one.
    static string Picture(string contentType, byte[] bytes) =>
        $"data:{contentType};base64,{Convert.ToBase64String(bytes)}";

    sealed record Shown(DocumentRow Document, byte[] Bytes);

    static string Band(int score) =>
        score switch
        {
            >= 70 => "high",
            >= 30 => "middling",
            _ => "low"
        };
}
