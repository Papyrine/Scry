/// <summary>
/// The two assemblies a browser downloads say they may be trimmed, which is what has a Blazor
/// WebAssembly publish drop what an application never calls from them. Without the mark they are sent
/// whole. That they build under the trim analyzer is the build's to say, warnings being errors; this
/// only holds the mark in place.
/// </summary>
public class TrimmableTests
{
    [Test]
    [Arguments(typeof(ScryJson))]
    [Arguments(typeof(ScryClient))]
    public async Task TheAssembliesABrowserDownloadsAreMarkedTrimmable(Type type)
    {
        var marked = type.Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(_ => _ is {Key: "IsTrimmable", Value: "True"});

        await Assert.That(marked).IsTrue();
    }
}
