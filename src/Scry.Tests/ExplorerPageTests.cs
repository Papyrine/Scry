/// <summary>
/// The explorer's host page as one mapping serves it: the base href written in, the inline scripts
/// hashed into the <c>Content-Security-Policy</c>, and the entity tag of those same bytes. The
/// browser suite proves the policy lets the real page run; these pin the three against each other,
/// on pages the embedded one deliberately never is.
/// </summary>
public class ExplorerPageTests
{
    static ExplorerPage Build(string html, string route = "/scry", [Uri] string? queryEndpoint = null)
    {
        var options = new ScryExplorerOptions();
        if (queryEndpoint is not null)
        {
            options.QueryEndpoint = queryEndpoint;
        }

        return ScryExplorerExtensions.Build(html, route, options);
    }

    static string Sha256(string script) =>
        $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)))}'";

    /// <summary>
    /// The one the rewrite order exists for. A page that names the base inside a script is hashed
    /// after the substitution, so the hash is of the script the browser will actually parse — hashing
    /// the embedded text instead would name a script that is never served, and the browser would
    /// refuse the one that is.
    /// </summary>
    [Test]
    public async Task HashesTheScriptAsItIsServedNotAsItIsEmbedded()
    {
        var page = Build("<script>window.base = '__SCRY_BASE__';</script>");

        using (Assert.Multiple())
        {
            await Assert.That(page.Html).Contains("window.base = '/scry/';");
            await Assert.That(page.Policy).Contains(Sha256("window.base = '/scry/';"));
            await Assert.That(page.Policy).DoesNotContain(Sha256("window.base = '__SCRY_BASE__';"));
        }
    }

    /// <summary>
    /// The build is written in by the same rewrite, so it is hashed as it is served too: the embedded
    /// page has it in markup, but a script that ever names it must not lose its hash.
    /// </summary>
    [Test]
    public async Task WritesTheVersionInBeforeHashing()
    {
        var page = Build("<script>window.version = '__SCRY_VERSION__';</script>");
        var served = $"window.version = '{ExplorerAssets.Version}';";

        using (Assert.Multiple())
        {
            await Assert.That(page.Html).Contains(served);
            await Assert.That(page.Policy).Contains(Sha256(served));
            await Assert.That(page.Policy).DoesNotContain(Sha256("window.version = '__SCRY_VERSION__';"));
        }
    }

    /// <summary>
    /// The package's informational version with its commit cut to seven characters:
    /// v0.1.0-beta.14+1ebbf46.
    /// </summary>
    [Test]
    public async Task TheVersionIsShortened() =>
        await Assert.That(ExplorerAssets.Version).Matches(@"^v\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9a-f]{7})?$");

    /// <summary>Every inline script, in document order; the ones with a src are the origin's to allow.</summary>
    [Test]
    public async Task HashesEveryInlineScriptAndNoSourcedOne()
    {
        var page = Build(
            """
            <script src="first.js"></script>
            <script>one();</script>
            <script defer src="second.js"></script>
            <script type="module">two();</script>
            """);

        await Assert.That(page.Policy).Contains($"script-src 'self' 'wasm-unsafe-eval' {Sha256("one();")} {Sha256("two();")};");
    }

    /// <summary>
    /// A host-source has no room for userinfo, so an endpoint carrying credentials has to be reduced
    /// to its origin. Left in, the browser drops the expression as unparseable and refuses every call
    /// the explorer makes to the endpoint it was configured with.
    /// </summary>
    [Test]
    public async Task ConnectSrcNamesTheEndpointsOriginWithoutItsCredentials()
    {
        var page = Build("<p></p>", queryEndpoint: "https://user:pass@api.example.com:8443/scry/query");

        using (Assert.Multiple())
        {
            await Assert.That(page.Policy).Contains("connect-src 'self' https://api.example.com:8443;");
            await Assert.That(page.Policy).DoesNotContain("user:pass");
        }
    }

    [Test]
    [Arguments("/query", DisplayName = "a relative endpoint is the origin's own")]
    [Arguments("ftp://api.example.com/query", DisplayName = "a scheme the page cannot fetch over")]
    public async Task ConnectSrcIsTheOriginAloneFor([Uri] string queryEndpoint)
    {
        var page = Build("<p></p>", queryEndpoint: queryEndpoint);

        await Assert.That(page.Policy).Contains("connect-src 'self';");
    }

    /// <summary>The tag is of the served bytes, so two routes are two pages and two tags.</summary>
    [Test]
    public async Task TagsWhatIsServedRatherThanWhatIsEmbedded()
    {
        const string html = """<base href="__SCRY_BASE__" />""";

        var mounted = Build(html);
        var elsewhere = Build(html, route: "/tools/scry");

        using (Assert.Multiple())
        {
            await Assert.That(mounted.Html).Contains("""<base href="/scry/" />""");
            await Assert.That(elsewhere.Html).Contains("""<base href="/tools/scry/" />""");
            await Assert.That(mounted.Tag).IsNotEqualTo(elsewhere.Tag);
            // Quoted as the header wants it, and the same page tags the same way twice.
            await Assert.That(mounted.Tag).StartsWith("\"").And.EndsWith("\"");
            await Assert.That(Build(html).Tag).IsEqualTo(mounted.Tag);
        }
    }

    /// <summary>
    /// The embedded page through the same builder. What the browser suite proves at the far end, this
    /// pins at the near one: the real page has exactly the two inline scripts the policy names, its
    /// base href is the route it was mounted at, and its loading screen says which build it is.
    /// </summary>
    [Test]
    public async Task BuildsTheEmbeddedPage()
    {
        var page = ScryExplorerExtensions.Build(
            ExplorerAssets.Instance.ReadText("index.html"),
            "/tools/scry",
            new());
        var hashes = ExplorerAssets.InlineScriptHashes(page.Html);

        using (Assert.Multiple())
        {
            await Assert.That(page.Html).Contains("""<base href="/tools/scry/" />""");
            await Assert.That(page.Html).DoesNotContain("__SCRY_BASE__");
            await Assert.That(page.Html).Contains($"""<p class="blazor-boot-version">{ExplorerAssets.Version}</p>""");
            await Assert.That(page.Html).DoesNotContain("__SCRY_VERSION__");
            await Assert.That(hashes).Count().IsEqualTo(2);
            await Assert.That(page.Policy).Contains($"script-src 'self' 'wasm-unsafe-eval' {string.Join(' ', hashes)};");
        }
    }

    /// <summary>
    /// The one asset a mapping cannot start without, and the one that goes missing silently: a build
    /// whose UI publish did not run still produces a package, and the only symptom is an explorer
    /// serving nothing. MapScryExplorer refuses to map without it, and this is what says that guard
    /// is not the thing failing.
    /// </summary>
    [Test]
    public async Task ThePackageEmbedsItsHostPage() =>
        await Assert.That(ExplorerAssets.Instance.HasAssets).IsTrue();

    /// <summary>
    /// The root mount. A base href of "//" is a scheme-relative url, which would send the whole app
    /// looking for its assets on a host named by whatever followed.
    /// </summary>
    [Test]
    public async Task TheRootRouteWritesASingleSlash()
    {
        var page = Build("""<base href="__SCRY_BASE__" />""", route: "/");

        await Assert.That(page.Html).Contains("""<base href="/" />""");
    }

    /// <summary>
    /// A host mounted under a prefix — UsePathBase, or one a proxy forwards — is reached under it,
    /// and the page's base href has to begin with it or every asset is asked for at an address nothing
    /// answers. The prefix is known only from a request, so the page is built per prefix and once:
    /// with and without a trailing slash is one prefix, none is the route alone, and each is its own
    /// tag. Bounded, since a forwarded prefix is whatever a client sent: past the bound a page is built
    /// for its request and kept by nobody.
    /// </summary>
    [Test]
    public async Task ThePageIsBuiltOncePerPrefixTheHostIsReachedUnder()
    {
        var built = new List<string>();
        var pages = new ServedPages<ExplorerPage>(
            prefix =>
            {
                built.Add(prefix);
                return Build("""<base href="__SCRY_BASE__" />""", prefix + "/scry");
            });

        var bare = pages.For(null);
        var prefixed = pages.For("/app");
        var slashed = pages.For("/app/");
        for (var forwarded = 0; forwarded < 20; forwarded++)
        {
            pages.For($"/forwarded{forwarded}");
        }

        pages.For("/forwarded19");

        using (Assert.Multiple())
        {
            await Assert.That(bare.Html).Contains("""<base href="/scry/" />""");
            await Assert.That(prefixed.Html).Contains("""<base href="/app/scry/" />""");
            await Assert.That(prefixed.Tag).IsNotEqualTo(bare.Tag);
            await Assert.That(slashed).IsSameReferenceAs(prefixed);
            await Assert.That(pages.For("")).IsSameReferenceAs(bare);
            await Assert.That(built.Count(_ => _ == "/app")).IsEqualTo(1);

            // Sixteen kept — none, /app, and the first fourteen forwarded — and the rest built again
            // each time they are asked for.
            await Assert.That(built.Count(_ => _ == "/forwarded13")).IsEqualTo(1);
            await Assert.That(built.Count(_ => _ == "/forwarded19")).IsEqualTo(2);
        }
    }

    /// <summary>
    /// The query endpoint the page is handed follows the same prefix: the page resolves a path from
    /// the root against its origin, so a host reached under <c>/app</c> has to hand it
    /// <c>/app/api/query</c>. An endpoint on another origin, and one relative to the page, already
    /// say where they are.
    /// </summary>
    [Test]
    [Arguments("/api/query", null, "/api/query")]
    [Arguments("/api/query", "", "/api/query")]
    [Arguments("/api/query", "/app", "/app/api/query")]
    [Arguments("/api/query", "/app/", "/app/api/query")]
    [Arguments("https://api.example.com/query", "/app", "https://api.example.com/query")]
    [Arguments("//api.example.com/query", "/app", "//api.example.com/query")]
    [Arguments("api/query", "/app", "api/query")]
    public async Task TheQueryEndpointIsWrittenUnderThePrefix([Uri] string endpoint, string? pathBase, string expected) =>
        await Assert.That(ScryExplorerExtensions.QueryEndpointUnder(endpoint, pathBase)).IsEqualTo(expected);
}
