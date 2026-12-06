namespace Scry;

/// <summary>The opening or closing line of a streamed result.</summary>
public sealed record ScryStreamMarker
{
    [JsonPropertyName(ScryStream.MarkerProperty)]
    public required string Kind { get; init; }

    /// <summary>Wire version, on the opening marker only.</summary>
    public int? Version { get; init; }

    /// <summary>The server's schema stamp, on the opening marker only.</summary>
    public string? Stamp { get; init; }

    /// <summary>Why the stream ended early, on a <see cref="ScryStream.Error"/> marker only.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// Which of the endpoint's answers <see cref="Error"/> is, where whoever wrote the marker said.
    /// Written by the hub on every failure, and by the stream endpoint on a failure after its first
    /// row — the one place its status could no longer say it — so a reader surfaces the marker as the
    /// failure that status would have been.
    /// </summary>
    public ScryErrorCode? Code { get; init; }

    /// <summary>
    /// What was wrong with a command's payload, on a <see cref="ScryErrorCode.InvalidPayload"/> marker
    /// only: what <see cref="ScryError.Errors"/> carries on the same refusal over HTTP.
    /// </summary>
    public IReadOnlyList<CommandError>? Errors { get; init; }

    /// <summary>
    /// Renamed enum values, on the opening marker only and only when the request's stamp differs from
    /// the server's — the same rule a single response follows, so rows read identically either way.
    /// </summary>
    public IReadOnlyList<EnumAlias>? EnumAliases { get; init; }
}