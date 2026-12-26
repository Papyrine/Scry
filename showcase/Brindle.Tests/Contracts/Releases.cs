using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// The contracts Brindle has released, as files under <c>showcase/contracts</c>: a folder for each,
/// holding what that release's server said of itself, what its clients sent, and what it needed of
/// the database. The newest folder is the release being built, and the tests here write it; every
/// older one is as it was the day it shipped, and the tests only read it.
/// </summary>
/// <remarks>
/// These are not Verify snapshots, though they are accepted the same way. A snapshot here is
/// scrubbed of schema stamps, and a release's stamp is the one thing these files have to keep: it
/// is how a request says which release wrote it.
/// </remarks>
static class Releases
{
    // begin-snippet: brindleContractCurrent
    /// <summary>
    /// The release being built. Raised by one in the first change after a release ships, which is
    /// what freezes the folder below it.
    /// </summary>
    public const int Current = 3;

    /// <summary>
    /// The oldest release whose clients are still answered. A client older than this is told to
    /// update, and nothing holds the server to what it asked.
    /// </summary>
    public const int Oldest = 1;
    // end-snippet

    public static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The releases still supported, oldest first, the one being built last.</summary>
    public static IEnumerable<int> Supported() =>
        Enumerable.Range(Oldest, Current - Oldest + 1);

    public static string Folder([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "contracts"));

    public static string File(int release, string name) =>
        Path.Combine(Folder(), $"v{release}", name);

    public static string Read(int release, string name) =>
        System.IO.File.ReadAllText(File(release, name));

    public static bool Has(int release, string name) =>
        System.IO.File.Exists(File(release, name));

    /// <summary>The stamp a release's clients carry: the one its server described itself with.</summary>
    public static string Stamp(int release) =>
        JsonNode.Parse(Read(release, "description.json"))!["schemaStamp"]!.GetValue<string>();

    /// <summary>
    /// Holds a file of the release being built to what the code now makes of it. Where they differ
    /// the new text is written beside it as <c>.received</c> and the test fails; moving that file
    /// over the other accepts the change, as with any snapshot.
    /// </summary>
    public static async Task Approve(string name, string content)
    {
        var path = File(Current, name);
        var received = Path.Combine(
            Path.GetDirectoryName(path)!,
            $"{Path.GetFileNameWithoutExtension(path)}.received{Path.GetExtension(path)}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        content = content.ReplaceLineEndings("\n");

        if (System.IO.File.Exists(path) &&
            (await System.IO.File.ReadAllTextAsync(path)).ReplaceLineEndings("\n") == content)
        {
            System.IO.File.Delete(received);
            return;
        }

        // No byte-order mark: the portal's build reads the description, and a bundler refuses one.
        await System.IO.File.WriteAllTextAsync(received, content, new UTF8Encoding(false));
        throw new InvalidOperationException(
            $"""
             The contract being built, v{Current}, is no longer what is in {name}.
             What it is now was written to {received}.
             Read the difference as a change to what clients may ask, and move that file over
             {path} to accept it.
             """);
    }
}
