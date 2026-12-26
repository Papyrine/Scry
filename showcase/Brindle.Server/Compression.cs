using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace Brindle.Server;

/// <summary>
/// Answers sent smaller. Rows are JSON with the same member names on every one, which is the kind of
/// text a compressor does best with: a page of the workboard goes out at a fraction of its size.
/// </summary>
public static class Compression
{
    // begin-snippet: brindleCompression
    public static IHostApplicationBuilder AddBrindleCompression(this IHostApplicationBuilder builder)
    {
        builder.Services.AddResponseCompression(
            _ =>
            {
                // The node is reached over TLS in some deployments and behind a gateway that ends it
                // in others, and compresses in both. What makes that safe is in the sign-in: the
                // cookie is SameSite=Strict, so a page on another site cannot have a visitor's
                // browser ask in their name, which the attack on compressed secrets needs.
                _.EnableForHttps = true;
                _.Providers.Add<BrotliCompressionProvider>();
                _.Providers.Add<GzipCompressionProvider>();

                // An answer with a picture in it, and an export's rows as they are written. An event
                // stream is in neither list: Scry marks each one as not to be encoded, since an
                // event held back to be compressed with the next is an event that arrives late.
                _.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, ScryBinary.ContentType, ScryStream.ContentType];
            });

        // The quick setting of each. An answer is made once and read once, so the time spent
        // making it smaller is paid on every request and the best setting never earns it back.
        builder.Services.Configure<BrotliCompressionProviderOptions>(_ => _.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(_ => _.Level = CompressionLevel.Fastest);
        return builder;
    }
    // end-snippet
}
