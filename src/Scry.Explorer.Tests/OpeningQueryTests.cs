public class OpeningQueryTests
{
    // The sample model opens as it always has, which is what the browser suite and the docs'
    // screenshots show.
    [Test]
    public async Task AModelWithAnEmployeeOpensOnIt() =>
        await Assert.That(OpeningQuery.For(Introspection("Department", "Employee"))).IsEqualTo(OpeningQuery.Default);

    [Test]
    public async Task AnyOtherModelOpensOnItsFirstSource() =>
        await Assert.That(OpeningQuery.For(Introspection("Invoice", "Customer"))).IsEqualTo("Query.Invoice.Where(_ => _.");

    [Test]
    public async Task AModelWithNoSourceHasNoOpening() =>
        await Assert.That(OpeningQuery.For(Introspection())).IsNull();

    static ScryIntrospection Introspection(params string[] sources) =>
        new(
            1,
            200,
            sources.Select(_ => new ScrySourceInfo(_, "Entity", $"{_}QueryModel")).ToList(),
            sources.Select(_ => new ScryTypeInfo($"{_}QueryModel", [new("Id", "int", false, false)])).ToList(),
            [])
        {
            SchemaStamp = "opening"
        };
}
