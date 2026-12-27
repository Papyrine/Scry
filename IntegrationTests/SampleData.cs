/// <summary>The sample model's database: one seeded template, cloned for each fixture that asks for one.</summary>
static class SampleData
{
    // A LocalDB instance apart from Sample.WebServer's, which has the default name and may be running, or
    // under the browser suite, while these are. The two declare their templates in different assemblies, so
    // on one instance each would rebuild the template under the other.
    public static SqlInstance<SampleContext> Instance { get; } = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ =>
        {
            SampleContext.Initialize(_);
            return Task.CompletedTask;
        },
        storage: Storage.FromSuffix<SampleContext>("Integration"));
}
