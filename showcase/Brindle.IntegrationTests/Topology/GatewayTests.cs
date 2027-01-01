/// <summary>
/// What the gateway answers itself, as against what it passes on: the staff app's files, each with
/// the policy that says what a browser may do with them.
/// </summary>
public class GatewayTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    // begin-snippet: brindlePolicySent
    [Test]
    [Arguments("")]
    [Arguments("claims/41")]
    [Arguments("css/app.css")]
    public async Task EverythingTheGatewayServesCarriesThePolicy(string path)
    {
        // The app's first page, a deep link answered with that page, and a file.
        using var client = Topology.Client(Topology.Url, new());

        using var response = await client.GetAsync(path);

        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(policy).Contains("default-src 'self'");
        await Assert.That(policy).Contains("script-src 'self' 'wasm-unsafe-eval'");
        await Assert.That(policy).Contains("style-src 'self'");
        await Assert.That(policy).Contains("frame-ancestors 'none'");

        // The two words that would undo it.
        await Assert.That(policy).DoesNotContain("unsafe-inline");
        await Assert.That(policy).DoesNotContain("'unsafe-eval'");
        await Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
    }
    // end-snippet

    [Test]
    public async Task WhatANodeAnsweredIsPassedOnAsItCame()
    {
        // The policy is about pages. An answer from the API is a node's own, and the gateway adds
        // nothing to it.
        using var client = Topology.Client(Topology.Url, new());

        using var response = await client.GetAsync("api/personas");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Headers.Contains("Brindle-Node")).IsTrue();
        await Assert.That(response.Headers.Contains("Content-Security-Policy")).IsFalse();
    }

    // begin-snippet: brindleCompressedAnswer
    [Test]
    public async Task AnAnswerIsSentCompressedToAClientThatCanReadItSo()
    {
        // Asked twice, as a browser asks and as a client that names no encoding does. The handler
        // under these clients decompresses nothing, so what is counted is what crossed the wire.
        var cookies = new CookieContainer();
        var desk = await Topology.As("marcus", Topology.Url, cookies);
        var asked = desk.Query.OpenClaims().Take(100).ToScryRequest();
        using var client = Topology.Client(Topology.Url, cookies);

        using var plain = await Ask(client, Routes.Query, asked, encoding: null);
        using var smaller = await Ask(client, Routes.Query, asked, encoding: "br");
        var whole = (await plain.Content.ReadAsByteArrayAsync()).Length;
        var sent = (await smaller.Content.ReadAsByteArrayAsync()).Length;

        await Assert.That(plain.Content.Headers.ContentEncoding).IsEmpty();
        await Assert.That(smaller.Content.Headers.ContentEncoding).IsEquivalentTo(["br"]);
        await Assert.That(sent * 3).IsLessThan(whole);
    }
    // end-snippet

    [Test]
    public async Task AHeldQueryIsNeverCompressed()
    {
        // An event is sent the moment there is one. A compressor would keep it until it had more.
        var cookies = new CookieContainer();
        var desk = await Topology.As("marcus", Topology.Url, cookies);
        using var client = Topology.Client(Topology.Url, cookies);

        using var held = await Ask(client, Routes.Query + "/subscribe", desk.Query.OpenClaims().Take(5).ToScryRequest(), encoding: "br");

        await Assert.That(held.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(held.Content.Headers.ContentType!.MediaType).IsEqualTo(ScryLive.ContentType);
        await Assert.That(held.Content.Headers.ContentEncoding).DoesNotContain("br");
    }

    static async Task<HttpResponseMessage> Ask(HttpClient client, string address, QueryRequest asked, string? encoding)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address);
        request.Content = JsonContent.Create(asked, options: ScryJson.Options);
        if (encoding is not null)
        {
            request.Headers.AcceptEncoding.ParseAdd(encoding);
        }

        // The headers are the answer to a held query: its body does not end.
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    // begin-snippet: brindleStaticAssets
    [Test]
    public async Task AFileNamedForItsContentsIsKeptForGoodAndAnyOtherIsCheckedByItsTag()
    {
        using var client = Topology.Client(Topology.Url, new());

        // The app's own assembly, under the name the build gave this version of it.
        var named = Builds
            .Assets("Brindle.Gateway")
            .First(_ => Regex.IsMatch(_, @"^_framework/Brindle\.Web\.[a-z0-9]+\.wasm$"));
        using var request = new HttpRequestMessage(HttpMethod.Get, named);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using var assembly = await client.SendAsync(request);

        await Assert.That(assembly.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(assembly.Headers.CacheControl!.ToString()).Contains("immutable");
        await Assert.That(assembly.Content.Headers.ContentEncoding).IsEquivalentTo(["gzip"]);

        // The stylesheet keeps its name from one version to the next, so a browser asks each time
        // and is told, by the tag it was given, that the copy it holds is the one.
        using var first = await client.GetAsync("css/app.css");
        using var again = new HttpRequestMessage(HttpMethod.Get, "css/app.css");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await client.SendAsync(again);

        await Assert.That(first.Headers.CacheControl!.NoCache).IsTrue();
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
    }
    // end-snippet

    /// <summary>
    /// Whatever address the app is opened at, and when the browser is told that the copy of the page
    /// it holds is the one: that copy's header may be an earlier build's.
    /// </summary>
    [Test]
    [Arguments("")]
    [Arguments("claims/41")]
    public async Task ThePageSaysWhatTheAppIsAboutToImport(string path)
    {
        using var client = Topology.Client(Topology.Url, new());

        using var page = await client.GetAsync(path);
        using var again = new HttpRequestMessage(HttpMethod.Get, path);
        again.Headers.IfNoneMatch.Add(page.Headers.ETag!);
        using var confirmed = await client.SendAsync(again);

        await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(page.Headers.CacheControl!.NoCache).IsTrue();
        await Assert.That(confirmed.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
        await Assert.That(confirmed.Headers.GetValues("Link")).IsEquivalentTo(page.Headers.GetValues("Link"));

        // The file that names the rest is first, which is the order they are imported in.
        var links = page.Headers.GetValues("Link").Single().Split(", ");
        await Assert.That(links).Count().IsEqualTo(Builds.StartScripts.Count);
        await Assert.That(links[0]).IsEqualTo("</_framework/dotnet.js>; rel=preload; as=script; crossorigin=anonymous");

        foreach (var script in Builds.StartScripts)
        {
            var link = links.Single(_ => script.IsMatch(Address(_)));
            await Assert.That(link).EndsWith("; rel=preload; as=script; crossorigin=anonymous");

            // The name this build gave it. One that was not served would be the page's own answer, since
            // the app is what every other address is answered with.
            using var file = await client.GetAsync(Address(link));
            await Assert.That(file.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(file.Content.Headers.ContentType!.MediaType).IsEqualTo("text/javascript");
        }
    }

    static string Address(string link) =>
        link[1..link.IndexOf('>')];
}
