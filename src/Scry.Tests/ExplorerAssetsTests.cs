/// <summary>
/// The explorer's embedded assets as they go out. Each is embedded as Brotli alone: a client that
/// reads it is sent those bytes, and any other the same asset decompressed. The browser suite boots
/// the page over the first; nothing but these reads the second, which is what a browser on plain http
/// to another machine is sent.
/// </summary>
public class ExplorerAssetsTests
{
    const string script = "_framework/dotnet.js";
    const string browser = "gzip, deflate, br, zstd";

    static async Task<WebApplication> Run(bool compresses = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddResponseCompression();
        var app = builder.Build();
        if (compresses)
        {
            app.UseResponseCompression();
        }

        app.MapGet("/{**path}", (HttpContext context, string path) => ExplorerAssets.Instance.Serve(context, path));
        await app.StartAsync();
        return app;
    }

    static async Task<HttpResponseMessage> Get(WebApplication app, string path, string? encodings, string? held = null)
    {
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/{path}");
        if (encodings is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", encodings);
        }

        if (held is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", held);
        }

        return await client.SendAsync(request);
    }

    static async Task<byte[]> Decompress(HttpResponseMessage response)
    {
        await using var stream = new BrotliStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    // The hash is as the browser checks it: of the decompressed bytes.
    static async Task<bool> Hashes(WebApplication app, string path, string hash)
    {
        using var response = await Get(app, path, browser);
        return response.StatusCode == HttpStatusCode.OK &&
               Convert.ToBase64String(SHA256.HashData(await Decompress(response))) == hash;
    }

    [Test]
    public async Task AClientThatReadsBrotliIsSentTheAssetAsItIsEmbedded()
    {
        await using var app = await Run();

        using var response = await Get(app, script, browser);
        using var plain = await Get(app, script, null);
        var sent = await response.Content.ReadAsByteArrayAsync();
        var whole = await plain.Content.ReadAsByteArrayAsync();

        using (Assert.Multiple())
        {
            await Assert.That(response.Content.Headers.ContentEncoding).IsEquivalentTo(["br"]);
            await Assert.That(response.Headers.Vary).IsEquivalentTo(["Accept-Encoding"]);
            await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/javascript");
            await Assert.That(sent.Length).IsLessThan(whole.Length);
            await Assert.That((await Decompress(response)).SequenceEqual(whole)).IsTrue();
        }
    }

    /// <summary>
    /// What a browser offers on plain http to another machine is the second of these. A wildcard is
    /// not taken for Brotli, and a quality of nought is a refusal of it.
    /// </summary>
    [Test]
    [Arguments(null)]
    [Arguments("gzip, deflate")]
    [Arguments("gzip, br;q=0")]
    [Arguments("*")]
    [Arguments("identity")]
    public async Task AnyOtherClientIsSentItDecompressed(string? encodings)
    {
        await using var app = await Run();

        using var response = await Get(app, script, encodings);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Content.Headers.ContentEncoding).IsEmpty();
            await Assert.That(response.Headers.Vary).IsEquivalentTo(["Accept-Encoding"]);
            await Assert.That(await response.Content.ReadAsStringAsync()).Contains("\"mainAssemblyName\": \"Scry.Explorer.Ui\"");
        }
    }

    /// <summary>
    /// A copy is confirmed only in the form it is held in. The 304 says what it varies by too, since a
    /// cache folds its headers into the copy it kept.
    /// </summary>
    [Test]
    public async Task EachFormIsConfirmedByItsOwnTag()
    {
        await using var app = await Run();

        using var brotli = await Get(app, script, browser);
        using var plain = await Get(app, script, null);
        var brotliTag = brotli.Headers.ETag!.ToString();
        var plainTag = plain.Headers.ETag!.ToString();

        using var brotliAgain = await Get(app, script, browser, brotliTag);
        using var plainAgain = await Get(app, script, null, plainTag);
        using var brotliHeldPlain = await Get(app, script, browser, plainTag);
        using var plainHeldBrotli = await Get(app, script, null, brotliTag);

        using (Assert.Multiple())
        {
            await Assert.That(brotliTag).IsNotEqualTo(plainTag);
            await Assert.That(brotliAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(brotliAgain.Headers.Vary).IsEquivalentTo(["Accept-Encoding"]);
            await Assert.That(brotliAgain.Headers.ETag!.ToString()).IsEqualTo(brotliTag);
            await Assert.That(plainAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(brotliHeldPlain.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(plainHeldBrotli.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
    }

    /// <summary>
    /// A host with response compression of its own leaves the Brotli form as it is, and compresses the
    /// decompressed one for a client that reads what the host writes.
    /// </summary>
    [Test]
    public async Task AHostThatCompressesDoesNotCompressTwice()
    {
        await using var app = await Run(compresses: true);

        using var plain = await Get(app, script, null);
        using var brotli = await Get(app, script, browser);
        using var gzip = await Get(app, script, "gzip");
        var whole = await plain.Content.ReadAsByteArrayAsync();
        await using var unzipped = new GZipStream(await gzip.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        await unzipped.CopyToAsync(buffer);

        using (Assert.Multiple())
        {
            await Assert.That(brotli.Content.Headers.ContentEncoding).IsEquivalentTo(["br"]);
            await Assert.That((await Decompress(brotli)).SequenceEqual(whole)).IsTrue();
            await Assert.That(gzip.Content.Headers.ContentEncoding).IsEquivalentTo(["gzip"]);
            await Assert.That(buffer.ToArray().SequenceEqual(whole)).IsTrue();
        }
    }

    /// <summary>
    /// The browser refuses an asset whose bytes are not the ones the boot manifest gives the hash of,
    /// and it hashes them decompressed. So a Brotli copy left over from an earlier publish would be an
    /// explorer that never starts.
    /// </summary>
    [Test]
    public async Task EveryAssetIsTheOneTheBootManifestNames()
    {
        await using var app = await Run();
        var manifest = ExplorerAssets.Instance.ReadText(script);
        var named = Regex.Matches(manifest, """
            "name": "([^"]+)",\s*"hash": "sha256-([^"]+)"
            """);
        var wrong = new List<string>();

        foreach (Match asset in named)
        {
            var name = asset.Groups[1].Value;
            if (!await Hashes(app, $"_framework/{name}", asset.Groups[2].Value))
            {
                wrong.Add(name);
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(named.Count).IsGreaterThan(100);
            await Assert.That(wrong).IsEmpty();
        }
    }

    /// <summary>
    /// The publish writes a link into the page for each script the runtime starts with, which is served
    /// naming a module. The browser drops a preload whose bytes are not the ones its link gives the hash
    /// of and fetches the script again, so a wrong link would be a slower start and nothing else. So
    /// would one naming a plain script, in Firefox, which no browser test here opens.
    /// </summary>
    [Test]
    public async Task ThePagePreloadsTheScriptsTheRuntimeStartsWith()
    {
        await using var app = await Run();
        var links = Regex.Matches(
            ExplorerAssets.Rewrite(ExplorerAssets.Instance.ReadText("index.html"), "/scry"),
            """
            <link href="([^"]+)" rel="modulepreload"[^>]* crossorigin="anonymous" integrity="sha256-([^"]+)" />
            """);
        var preloaded = new List<string>();
        var wrong = new List<string>();

        foreach (Match link in links)
        {
            var path = link.Groups[1].Value;
            // The module keeps the hash its package gave its name, which moves with the version.
            preloaded.Add(Regex.Replace(path, @"/BlazorBoot\.\w{10}\.", "/BlazorBoot."));
            if (!await Hashes(app, path, link.Groups[2].Value))
            {
                wrong.Add(path);
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(preloaded).IsEquivalentTo(
            [
                script,
                "_framework/dotnet.runtime.js",
                "_framework/dotnet.native.js",
                "_content/BlazorBoot/BlazorBoot.lib.module.js"
            ]);
            await Assert.That(wrong).IsEmpty();
        }
    }

    /// <summary>
    /// The build embeds an asset uncompressed where the publish made no Brotli copy of it, so an SDK
    /// that stopped making them would show as nothing but a package three times the size.
    /// </summary>
    [Test]
    public async Task OnlyTheHostPageIsEmbeddedUncompressed()
    {
        var uncompressed = typeof(ExplorerAssets).Assembly
            .GetManifestResourceNames()
            .Where(_ => _.StartsWith("scryui/") && !_.EndsWith(".br"));

        await Assert.That(uncompressed).IsEquivalentTo(["scryui/index.html"]);
    }

    /// <summary>The copies are how an asset is kept, and not addresses of their own.</summary>
    [Test]
    [Arguments("_framework/dotnet.js.br")]
    [Arguments("_framework/missing.dll")]
    public async Task NothingIsServedAt(string path)
    {
        await using var app = await Run();

        using var response = await Get(app, path, browser);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
}
