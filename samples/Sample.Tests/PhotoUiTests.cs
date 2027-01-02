/// <summary>
/// The /commands/photo page in a real browser, against the real server: a file from a file box, read by
/// Blazor, sent after its command by the browser's own fetch, and stored by the handler that reads it.
/// </summary>
/// <remarks>
/// A fixture of its own, since these write a photo that the home page's baseline draws. Each test gives
/// one to an employee of its own.
/// </remarks>
[Category("Browser")]
[ParallelGroup(Writing)]
[NotInParallel(nameof(PhotoUiTests))]
public class PhotoUiTests :
    BrowserFixture
{
    const string drawing = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 8 8\"><circle cx=\"4\" cy=\"4\" r=\"4\" fill=\"#c9a227\"/></svg>";

    [Test]
    public async Task AFileFromTheFileBoxIsStored()
    {
        var page = await NewPageAsync();
        var sent = Sent(page);
        await Open(page);

        await Send(page, "Alice", "face.svg", "image/svg+xml", drawing);

        await Assertions.Expect(Status(page)).ToHaveTextAsync("The photo was saved.", timeout: 15_000);
        await Assertions.Expect(page.Locator("[data-testid=face]")).ToHaveAttributeAsync(
            "src",
            $"data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(drawing))}",
            timeout: 15_000);
        await Assert.That(sent.Single()).StartsWith("multipart/mixed; boundary=");
    }

    // Read by the handler alone, so this is its own refusal coming back.
    [Test]
    public async Task AFileThatIsNotWhatItSaysIsRefusedByTheHandler()
    {
        var page = await NewPageAsync();
        await Open(page);

        await Send(page, "Carol", "face.svg", "image/svg+xml", "<html/>");

        await Assertions.Expect(Status(page)).ToHaveTextAsync("This is not an SVG image.", timeout: 15_000);
        await Assertions.Expect(page.Locator("[data-testid=face]")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task AFileTheCommandDoesNotTakeIsNeverSent()
    {
        var page = await NewPageAsync();
        var sent = Sent(page);
        await Open(page);

        await Send(page, "Carol", "face.svg", "image/svg+xml", new('x', 200_001));
        await Assertions.Expect(Status(page)).ToContainTextAsync("The file 'Photo' may be at most 200000 bytes.", timeout: 15_000);

        await Send(page, "Carol", "face.png", "image/png", "png");
        await Assertions.Expect(Status(page)).ToContainTextAsync("The file 'Photo' has to be image/svg+xml.", timeout: 15_000);

        await Assert.That(sent).IsEmpty();
    }

    async Task Open(IPage page)
    {
        await page.GotoAsync($"{BaseUrl}/commands/photo");
        await page.WaitForSelectorAsync("#photo[data-ready='true']");
    }

    static ILocator Status(IPage page) =>
        page.Locator("[data-testid=command-status]");

    static async Task Send(IPage page, string employee, string name, string type, string content)
    {
        await page.Locator("#photo-employee").SelectOptionAsync(new SelectOptionValue {Label = employee});
        await page.Locator("#photo-file").SetInputFilesAsync(
            new FilePayload
            {
                Name = name,
                MimeType = type,
                Buffer = Encoding.UTF8.GetBytes(content)
            });
        await page.Locator("#photo-submit").ClickAsync();
    }

    // The content type of each command the page sends from here on.
    static ConcurrentQueue<string> Sent(IPage page)
    {
        var sent = new ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/command", StringComparison.Ordinal))
            {
                sent.Enqueue(request.Headers.GetValueOrDefault("content-type", ""));
            }
        };
        return sent;
    }
}
