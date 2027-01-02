/// <summary>A file written only where what it holds would change.</summary>
static class ChangedFile
{
    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="full"/>, unless it holds them already. Written
    /// whole and then moved into place, so whatever watches the file never reads half of one.
    /// </summary>
    public static void Write(string full, byte[] bytes)
    {
        if (File.Exists(full) &&
            File.ReadAllBytes(full).AsSpan().SequenceEqual(bytes))
        {
            return;
        }

        var directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);
        var writing = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(writing, bytes);
            File.Move(writing, full, overwrite: true);
        }
        finally
        {
            File.Delete(writing);
        }
    }
}
