namespace Scry;

/// <summary>
/// What client versions have sent, as read from a <see cref="IScryUsageStore"/> or from the file one
/// was exported to. What <see cref="ScryProcessor.CheckClients"/> checks a model against.
/// </summary>
/// <param name="clients">The client versions.</param>
public sealed class ScryClientUsage(IReadOnlyList<ScryUsageClient> clients)
{
    /// <summary>The client versions, by release and then by stamp.</summary>
    public IReadOnlyList<ScryUsageClient> Clients { get; } =
    [
        .. clients
            .OrderBy(_ => _.Release, StringComparer.Ordinal)
            .ThenBy(_ => _.Stamp, StringComparer.Ordinal)
    ];

    /// <summary>Reads the file <see cref="Save"/> or <see cref="ScryMemoryUsageStore.Export"/> wrote.</summary>
    /// <exception cref="InvalidDataException">The file is not one, or a later version wrote it.</exception>
    public static ScryClientUsage Load(string path) =>
        UsageFile.Read(File.ReadAllText(path), path);

    /// <summary>
    /// Writes everything here to a file, with its days and counts. The same content is always the same
    /// bytes, and a file that already holds them is left alone.
    /// </summary>
    public void Save(string path) =>
        ChangedFile.Write(Path.GetFullPath(path), UsageFile.Write(this));
}
