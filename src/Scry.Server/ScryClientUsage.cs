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

    // begin-snippet: clientUsageLoad
    /// <summary>
    /// Reads the file that <see cref="Save"/>, <see cref="ScryMemoryUsageStore.Export"/> or
    /// <see cref="ScryServiceExtensions.MapScryClientUsage"/> wrote, and any others, as one: what a test
    /// run exported, and what a running server did.
    /// </summary>
    /// <remarks>
    /// A client version that is in several of them is one client, which sent what each of them says.
    /// What one of them has no day for, such as anything a test sends, has none here either, so that no
    /// window leaves it out.
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// A file is not one, or a later version wrote it. A list of trusted queries is not one.
    /// </exception>
    public static ScryClientUsage Load(string path, params string[] others)
        // end-snippet
    {
        string[] paths = [path, .. others];
        return new(
        [
            .. paths
                .SelectMany(_ => UsageFile.Read(File.ReadAllText(_), _).Clients)
                // By its label as well. A release that left the model as it was has the stamp of the one
                // before, and is still a release.
                .GroupBy(_ => (_.Stamp, _.Release))
                .Select(_ => UsageTable.Together([.. _]))
        ]);
    }

    /// <summary>
    /// Writes everything here to a file, with its days and counts. The same content is always the same
    /// bytes, and a file that already holds them is left alone.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The file is a list of trusted queries, which this does not write over.
    /// </exception>
    public void Save(string path)
    {
        if (TrustedFile.IsAt(path))
        {
            throw new InvalidDataException(TrustedFile.NotUsage(path));
        }

        ChangedFile.Write(Path.GetFullPath(path), UsageFile.Write(this));
    }
}
