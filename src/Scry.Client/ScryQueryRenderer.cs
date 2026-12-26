namespace Scry;

/// <summary>
/// Renders a wire <see cref="QueryRequest"/> back into the C# LINQ snippet dialect the query
/// explorer accepts — the inverse of the capture the client performs. A rendered snippet
/// round-trips: translating it through <c>ToScryRequest</c> produces the original request,
/// byte for byte.
/// </summary>
/// <remarks>
/// For tooling that shows a person what a request asks: a debug panel, a log viewer, an
/// explanation of a screen. Nothing is contacted and nothing runs.
/// </remarks>
public static class ScryQueryRenderer
{
    /// <summary>
    /// Renders the request, or returns false where no faithful snippet exists: a request that
    /// compares a <c>[Sensitive]</c> member with a constant, since the constant is the secret and a
    /// snippet is made to be shown; a terminal or a shape the dialect cannot spell so that it
    /// translates back to the same bytes; or a source this process has built no query over, whose
    /// generated model is then unknown here.
    /// </summary>
    public static bool TryRender(QueryRequest request, [NotNullWhen(true)] out string? code) =>
        TryRender(request, out code, out _);

    /// <summary>Renders the request, also reporting why rendering was refused.</summary>
    internal static bool TryRender(QueryRequest request, [NotNullWhen(true)] out string? code, out RenderRefusal refusal) =>
        Render(request, SensitiveModel.ModelFor(request.Root), out code, out refusal);

    /// <summary>
    /// Renders against an explicitly supplied root model, for callers outside the ambient source
    /// registry — a sidecar reading requests this process never captured.
    /// </summary>
    internal static bool TryRender(QueryRequest request, Type rootModel, [NotNullWhen(true)] out string? code, out RenderRefusal refusal) =>
        Render(request, rootModel, out code, out refusal);

    static bool Render(QueryRequest request, Type? rootModel, out string? code, out RenderRefusal refusal)
    {
        code = null;

        // The gate comes first: a request that has to travel in a body carries a secret in a
        // constant, and a snippet — minted into a shareable link — must not. A sensitive member
        // that is only ordered by or projected does not trip this, exactly as the transport rule.
        if (ScryClient.RequiresBody(request))
        {
            refusal = RenderRefusal.SensitiveConstants;
            return false;
        }

        try
        {
            code = new QueryRenderer(rootModel).Render(request);
            refusal = RenderRefusal.None;
            return true;
        }
        catch (RenderRefusalException refused)
        {
            refusal = refused.Refusal;
            return false;
        }
    }
}
