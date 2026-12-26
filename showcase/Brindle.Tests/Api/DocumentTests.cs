using System.Net.Http.Json;
using Scry.Linq;
using DocumentKind = Scry.Generated.DocumentKind;
using JobStatus = Brindle.Model.JobStatus;

/// <summary>
/// A claim's files. A list of them carries a small preview of each photo and nothing of any file;
/// a file is fetched when somebody opens it, by a request of its own that the server decides again.
/// </summary>
public class DocumentTests
{
    static readonly byte[] png = [0x89, 0x50, 0x4E, 0x47];

    // begin-snippet: brindleDocumentListing
    [Test]
    public async Task AListCarriesAPreviewOfEachPhotoAndNoFile()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var documents = await desk.Query.DocumentsOn(Stories.Kitchen(app)).ToListAsync();

        // One request, however many files there are and whatever they weigh.
        await Assert.That(desk.Traffic.Requests.Select(_ => _.Path)).IsEquivalentTo([ApiHost.QueryRoute]);

        // The photo's preview came with its row, as the bytes of a picture. A report has none.
        var photo = documents.Single(_ => _.Kind == DocumentKind.Photo);
        var report = documents.Single(_ => _.Kind == DocumentKind.AssessorReport);
        await Assert.That(photo.Thumbnail!.Take(4)).IsEquivalentTo(png, CollectionOrdering.Matching);
        await Assert.That(photo.Thumbnail!.Length).IsLessThan(2_000);
        await Assert.That(report.Thumbnail).IsNull();
    }
    // end-snippet

    // begin-snippet: brindleDocumentOpened
    [Test]
    public async Task AFileIsFetchedWhenItIsOpenedAndIsWhatItsRowSays()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var documents = await desk.Query.DocumentsOn(Stories.Kitchen(app)).ToListAsync();
        var photo = documents.Single(_ => _.Kind == DocumentKind.Photo);
        var report = documents.Single(_ => _.Kind == DocumentKind.AssessorReport);

        var picture = await Bytes(photo.File);
        var page = await Bytes(report.File);

        // Each open was a request of its own, to its own address.
        string[] paths = [ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/attachment", $"{ApiHost.QueryRoute}/attachment"];
        await Assert.That(desk.Traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(paths, CollectionOrdering.Matching);

        await Assert.That(picture.Take(4)).IsEquivalentTo(png, CollectionOrdering.Matching);
        await Assert.That(picture.LongLength).IsEqualTo(photo.Size);
        await Assert.That(Encoding.ASCII.GetString(page, 0, 5)).IsEqualTo("%PDF-");
        await Assert.That(page.LongLength).IsEqualTo(report.Size);

        // One column holds both, and each is served as the type its own row records.
        using var asPicture = await Fetch(desk.Http, photo.Id);
        using var asPage = await Fetch(desk.Http, report.Id);
        await Assert.That(asPicture.Content.Headers.ContentType!.MediaType).IsEqualTo("image/png");
        await Assert.That(asPage.Content.Headers.ContentType!.MediaType).IsEqualTo("application/pdf");

        // A download and never a page: a browser sent to this address saves what it is given.
        await Assert.That(asPicture.Content.Headers.ContentDisposition!.DispositionType).IsEqualTo("attachment");
    }
    // end-snippet

    [Test]
    public async Task WhoIsHandedWhichFile()
    {
        // Every file on two claims, asked for by its key as each persona: by somebody who was shown
        // the row, and by somebody who guessed the number. A file is handed over or it is a 404,
        // and nothing says which kind of 404 it was.
        var app = await SharedApp.Instance;
        var files = Files(app, Stories.Roof(app), "roof").Concat(Files(app, Stories.Kitchen(app), "kitchen")).ToList();

        var desks = new List<object>();
        foreach (var persona in Brindle.Server.Personas.All)
        {
            var desk = await app.As(persona.Login);
            var handed = new Dictionary<string, int>();
            foreach (var (id, name) in files)
            {
                using var response = await Fetch(desk.Http, id);
                handed[name] = (int)response.StatusCode;
            }

            desks.Add(
                new
                {
                    persona.Login,
                    persona.Title,
                    Handed = handed
                });
        }

        await Verify(desks);
    }

    // begin-snippet: brindleDocumentFinishedJob
    [Test]
    public async Task AFirmIsNotHandedTheFilesOfAJobItHasFinished()
    {
        await using var app = await BrindleApp.Start("DocumentsFinished");
        var roof = Stories.Roof(app);
        var firm = await app.As("tomas");
        var listed = await firm.Query.DocumentsOn(roof).ToListAsync();
        var photo = listed.First(_ => _.Kind == DocumentKind.Photo);

        // Working on the roof, it is handed the photo of it.
        await Assert.That((await Bytes(photo.File)).Length).IsGreaterThan(0);

        await using (var context = app.NewContext())
        {
            var job = context.RepairJobs.Single(_ => _.ClaimId == roof);
            job.Status = JobStatus.Completed;
            await context.SaveChangesAsync();
        }

        // The job done, the list is what it was: the firm's record of the work. The handle it
        // holds is the same handle, and it opens nothing.
        var after = await firm.Query.DocumentsOn(roof).ToListAsync();
        await Assert.That(after.Count).IsEqualTo(listed.Count);

        var refused = await Assert.ThrowsAsync<ScryRequestException>(() => Bytes(photo.File));
        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
    // end-snippet

    [Test]
    public async Task ARefusalAndAFileThatIsNotThereAreTheSameAnswer()
    {
        var app = await SharedApp.Instance;
        var firm = await app.As("tomas");
        var kitchen = Files(app, Stories.Kitchen(app), "kitchen").First().Id;

        using var hidden = await Fetch(firm.Http, kitchen);
        using var absent = await Fetch(firm.Http, int.MaxValue);

        await Assert.That(hidden.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(absent.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await hidden.Content.ReadAsStringAsync()).IsEqualTo(await absent.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task NobodySignedInIsHandedNothing()
    {
        var app = await SharedApp.Instance;
        var kitchen = Files(app, Stories.Kitchen(app), "kitchen").First().Id;
        using var http = app.Anonymous();

        using var response = await Fetch(http, kitchen);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    static async Task<byte[]> Bytes(ScryAttachment file)
    {
        await using var stream = await file.OpenAsync();
        var buffer = new MemoryStream();
        await stream!.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    // What a handle sends when it is opened, written out: the source, the member and the row's key.
    // A caller needs no handle to send it, which is why the server decides every fetch afresh.
    static Task<HttpResponseMessage> Fetch(HttpClient http, int id) =>
        http.PostAsync(
            $"{ApiHost.QueryRoute}/attachment",
            JsonContent.Create(
                AttachmentRequest.Create("ClaimDocument", "Content", [new(id.ToString(System.Globalization.CultureInfo.InvariantCulture), ClrTypeTag.Int32)]),
                options: ScryJson.Options));

    static List<(int Id, string Name)> Files(BrindleApp app, int claim, string story)
    {
        using var context = app.NewContext();
        return
        [
            .. context.ClaimDocuments
                .Where(_ => _.ClaimId == claim)
                .OrderBy(_ => _.UploadedAt)
                .ThenBy(_ => _.Id)
                .Select(_ => new {_.Id, _.FileName})
                .AsEnumerable()
                .Select(_ => (_.Id, $"{story}/{_.FileName}"))
        ];
    }
}
