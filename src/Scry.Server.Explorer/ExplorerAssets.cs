namespace Scry;

/// <summary>
/// Serves the embedded Blazor WASM explorer assets. The published <c>wwwroot</c> was embedded as
/// manifest resources under the <c>scryui/</c> prefix (see Scry.Server.Explorer.csproj); this maps
/// request paths back to those resources and supplies the content types a Blazor WASM app needs.
/// </summary>
/// <remarks>
/// All but the host page are embedded as the Brotli copy the publish made of them, which is what a
/// client that reads Brotli is sent. Any other is sent the same asset decompressed as it goes out:
/// browsers offer Brotli only where the connection is secure or the machine is their own, so an
/// explorer opened over plain http on another machine is one of those.
/// </remarks>
sealed partial class ExplorerAssets
{
    const string prefix = "scryui/";

    // What an asset embedded compressed is named with, after the path it is asked for by.
    const string brotliExtension = ".br";

    // Every embedded path with the hash of its contents, written by the embedding target so a
    // changed asset recompiles this assembly. Read here for a second purpose: the hash is the
    // asset's ETag.
    const string stamp = "scryui.stamp";

    static Lazy<ExplorerAssets> lazy = new(() => new());

    public static ExplorerAssets Instance => lazy.Value;

    Assembly assembly = typeof(ExplorerAssets).Assembly;
    Dictionary<string, Asset> pathToAsset = new(StringComparer.OrdinalIgnoreCase);

    // The hash is of the bytes embedded, or null for an asset the stamp does not list.
    sealed record Asset(string Resource, bool Compressed, string? Hash);

    ExplorerAssets()
    {
        var hashes = ReadStamp();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = Normalize(name[prefix.Length..]);
            var hash = hashes.GetValueOrDefault(path);
            var compressed = path.EndsWith(brotliExtension, StringComparison.OrdinalIgnoreCase);
            if (compressed)
            {
                path = path[..^brotliExtension.Length];
            }

            pathToAsset[path] = new(name, compressed, hash);
        }
    }

    // One line per asset: the path, a space, the hash. The path is written by MSBuild, so its
    // separators are the build machine's.
    Dictionary<string, string> ReadStamp()
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var stream = assembly.GetManifestResourceStream(stamp);
        if (stream is null)
        {
            return hashes;
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var split = line.LastIndexOf(' ');
            if (split <= 0)
            {
                continue;
            }

            hashes[Normalize(line[..split])] = line[(split + 1)..];
        }

        return hashes;
    }

    /// <summary>
    /// True once the embedded UI is present. Asks for the host page rather than counting resources:
    /// it is the one asset a mapping cannot start without, and the only one whose absence would
    /// otherwise surface as an exception mid-request.
    /// </summary>
    public bool HasAssets => pathToAsset.ContainsKey("index.html");

    /// <summary>
    /// The build, as the loading screen shows it: <c>v0.1.0-beta.14+1ebbf46</c>, the package's
    /// informational version with its commit cut to seven characters. On the loading screen because
    /// that is what shows before .NET is running, so a page a browser kept from an earlier deploy, or
    /// one that never starts, still says which build it is.
    /// </summary>
    public static string Version { get; } = ReadVersion();

    static string ReadVersion()
    {
        var version = typeof(ExplorerAssets).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (version is null)
        {
            return "";
        }

        var plus = version.IndexOf('+');
        if (plus >= 0 && version.Length > plus + 8)
        {
            version = version[..(plus + 8)];
        }

        return $"v{version}";
    }

    /// <summary>
    /// The embedded page with what only the server knows written in: the base href of the route it is
    /// mounted at, and the build it is. What both explorers serve, and what they hash and tag — so this
    /// runs first, and a token that ever moves inside a script takes its hash with it.
    /// </summary>
    /// <remarks>
    /// The preload links are written over as well. The publish names each script as a plain one, and
    /// every one of them is imported, as a module. Chromium and WebKit give an import either; Firefox
    /// keeps the two apart, so it fetched the four, used none of them, and asked for each again.
    /// </remarks>
    [return: Html]
    public static string Rewrite(string html, string basePath) =>
        html
            .Replace("__SCRY_BASE__", basePath.TrimEnd('/') + "/")
            .Replace("__SCRY_VERSION__", Version)
            .Replace("rel=\"preload\" as=\"script\"", "rel=\"modulepreload\"");

    /// <summary>
    /// The <c>'sha256-…'</c> source expressions for <paramref name="html"/>'s inline scripts, in
    /// document order. What a <c>script-src</c> lists to allow exactly those scripts and no other
    /// inline one.
    /// </summary>
    /// <remarks>
    /// Takes the page rather than reading it, so the caller hashes the text it is about to serve: a
    /// hash read off the embedded page instead would be right only for as long as no serve-time
    /// rewrite reached inside a script, and wrong silently — the browser refuses the script and the
    /// explorer never boots. Hashes at all rather than a nonce because the page then stays the same
    /// bytes on every serve, which is what its ETag needs; a nonce would be minted per response and
    /// every revalidation would be a download.
    /// </remarks>
    public static IReadOnlyList<string> InlineScriptHashes(string html)
    {
        var hashes = new List<string>();
        foreach (Match match in InlineScript().Matches(html))
        {
            // The browser hashes exactly the element's text, whitespace included, so the capture keeps
            // it whole — and reads it off the same normalized text the page is served as.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(match.Groups[1].Value));
            hashes.Add($"'sha256-{Convert.ToBase64String(hash)}'");
        }

        return hashes;
    }

    // A script element carrying no src: the ones whose text the page itself holds.
    [GeneratedRegex(@"<script(?![^>]*\ssrc\s*=)[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();

    /// <summary>
    /// Answers a request for an embedded asset: as it is embedded for a client that reads Brotli,
    /// decompressed for one that does not, and a 404 for a path nothing is embedded at.
    /// </summary>
    public IResult Serve(HttpContext context, string path)
    {
        if (!pathToAsset.TryGetValue(Normalize(path), out var asset))
        {
            return Results.NotFound();
        }

        var headers = context.Response.Headers;
        var brotli = asset.Compressed && AcceptsBrotli(context.Request);
        if (asset.Compressed)
        {
            // On the 304 as well, and appended to whatever the host varies by: a cache in between must
            // not hand the Brotli bytes to a client that did not ask for them.
            headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        }

        if (Unchanged(context, Tag(asset, brotli)))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        if (brotli)
        {
            headers.ContentEncoding = "br";
            return Results.Stream(assembly.GetManifestResourceStream(asset.Resource)!, ContentType(path));
        }

        return Results.Stream(Open(asset), ContentType(path));
    }

    // The two forms are different bytes, so each has a tag of its own: with one between them, a copy
    // kept in one form would be confirmed for a client that can only read the other.
    static string? Tag(Asset asset, bool brotli)
    {
        if (asset.Hash is null)
        {
            return null;
        }

        return brotli ? $"\"{asset.Hash}-br\"" : $"\"{asset.Hash}\"";
    }

    // By name alone. A wildcard is not taken for it: the clients that send one are not browsers, and
    // the decompressed asset is right for any client.
    static bool AcceptsBrotli(HttpRequest request) =>
        StringWithQualityHeaderValue.TryParseList(request.Headers.AcceptEncoding, out var accepted) &&
        accepted.Any(_ => _.Value.Equals("br", StringComparison.OrdinalIgnoreCase) && _.Quality != 0);

    /// <summary>
    /// Sets the response's cache validators and answers whether the caller already holds the bytes.
    /// </summary>
    /// <remarks>
    /// Every asset asks to be revalidated rather than cached blind or not at all. The
    /// <c>_framework</c> names are stable across releases — the query explorer's executor fetches the
    /// client and wire assemblies by name — so a cache that kept an old assembly under a new boot
    /// manifest would fail the integrity check the manifest declares, and one that kept nothing would
    /// download the runtime on every visit. A tag from the embedded content hash makes an unchanged
    /// asset a 304 and a changed one new bytes, at the cost of one conditional request each.
    /// </remarks>
    public static bool Unchanged(HttpContext context, string? tag)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-cache";
        if (tag is null)
        {
            return false;
        }

        var ours = new EntityTagHeaderValue(tag);
        headers.ETag = ours.ToString();
        return EntityTagHeaderValue.TryParseList(context.Request.Headers.IfNoneMatch, out var held) &&
               held.Any(_ => _.Equals(EntityTagHeaderValue.Any) || _.Compare(ours, useStrongComparison: false));
    }

    // The asset as it was published, whichever way it is embedded.
    Stream Open(Asset asset)
    {
        var stream = assembly.GetManifestResourceStream(asset.Resource)!;
        return asset.Compressed ? new BrotliStream(stream, CompressionMode.Decompress) : stream;
    }

    // An embedded asset of any kind: the page, a script, a stylesheet.
    [return: Any]
    public string ReadText(string path)
    {
        using var stream = Open(pathToAsset[Normalize(path)]);
        using var reader = new StreamReader(stream);

        // Line endings as the HTML parser normalizes them, so a hash computed over this text is the
        // hash a browser computes over the script it parsed out of the same bytes.
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    static string Normalize(string path) =>
        path.Replace('\\', '/').TrimStart('/');

    static string ContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html",
            ".js" => "text/javascript",
            ".mjs" => "text/javascript",
            ".css" => "text/css",
            ".wasm" => "application/wasm",
            ".json" => "application/json",
            ".ico" => "image/x-icon",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".ttf" => "font/ttf",
            // .dll/.dat/.blat/.pdb and anything else: opaque binary the runtime fetches by name.
            _ => "application/octet-stream"
        };
}

/// <summary>
/// The host page as it is served under each prefix a request arrives with. The page's base href has
/// to begin with the host's <c>PathBase</c> — set by <c>UsePathBase</c>, or forwarded by a proxy — or
/// every asset the page names is asked for at an address nothing answers; and a request is the first
/// anything knows of the prefix. So the page is built once per prefix, its policy and its tag with
/// it, since both follow from the text. Bounded, because a forwarded prefix is whatever a client
/// sent: past the bound a page is built for its request and kept by nobody.
/// </summary>
sealed class ServedPages<TPage>(Func<string, TPage> build)
    where TPage : class
{
    // More than a host is mounted under, and few enough that a client sending a new prefix with
    // every request holds next to nothing.
    const int most = 16;

    Lock gate = new();
    Dictionary<string, TPage> pages = new(StringComparer.Ordinal);

    /// <summary>The page for the prefix a request arrived under: its <c>PathBase</c>, or none.</summary>
    public TPage For(string? prefix)
    {
        prefix = (prefix ?? "").TrimEnd('/');
        lock (gate)
        {
            if (pages.TryGetValue(prefix, out var kept))
            {
                return kept;
            }
        }

        // Built outside the lock: two requests arriving at once under a new prefix build it twice,
        // which costs less than every request waiting on a hash.
        var page = build(prefix);
        lock (gate)
        {
            if (pages.Count < most)
            {
                pages.TryAdd(prefix, page);
            }
        }

        return page;
    }
}
