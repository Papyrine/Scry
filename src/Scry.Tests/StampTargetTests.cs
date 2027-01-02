using System.Xml.Linq;

/// <summary>
/// The target that hashes the model for the generator, which the package carries and every project here that
/// references the generator writes out for itself. One that hashed less would build a client that says
/// nothing of an edit to the model's comments, and nothing else would notice.
/// </summary>
public class StampTargetTests
{
    [Test]
    public async Task EveryProjectHashesWhatThePackageDoes()
    {
        var root = Root();
        var shipped = Target(Path.Combine(root, "src", "Scry.Client", "buildTransitive", "Scry.Client.targets"))!;
        string[] trees = ["IntegrationTests", "samples", "showcase"];
        var written = trees
            .Select(_ => Path.Combine(root, _))
            .SelectMany(_ => Directory.EnumerateDirectories(_).Prepend(_))
            .SelectMany(_ => Directory.EnumerateFiles(_, "*.csproj"))
            .Select(_ => (Project: Path.GetFileName(_), Target: Target(_)))
            .Where(_ => _.Target is not null)
            .ToList();

        using (Assert.Multiple())
        {
            await Assert.That(written.Count).IsGreaterThanOrEqualTo(8);
            foreach (var (project, target) in written)
            {
                await Assert.That(target).IsEqualTo(shipped).Because(project);
            }
        }
    }

    // What the target does, without its comments and without the condition it runs under, which the package
    // alone has to ask for both halves of.
    static string? Target(string path)
    {
        var target = XDocument
            .Parse(File.ReadAllText(path))
            .Descendants("Target")
            .SingleOrDefault(_ => (string?) _.Attribute("Name") == "ComputeScryStamp");
        if (target is null)
        {
            return null;
        }

        target
            .DescendantNodes()
            .OfType<XComment>()
            .Remove();
        target.Attribute("Condition")!.Remove();
        return target.ToString();
    }

    static string Root([CallerFilePath] string sourceFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));
}
