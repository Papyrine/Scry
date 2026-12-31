/// <summary>
/// The two spellings a projection member has on the wire: one reading the member it is named for
/// travels as a bare string, everything else as an object. <c>WireShapeTests</c> pins what each
/// spelling looks like across the operator set; this pins that a member has only one of them, which is
/// what lets a request be keyed on its bytes.
/// </summary>
public class ProjectionMemberEncodingTests
{
    [Test]
    public async Task AMemberReadingItsOwnNameTravelsAsAString() =>
        await Assert.That(Serialize(new("Active", new NodeValue(new MemberNode(["Active"]))))).Contains("\"members\":[\"Active\"]");

    [Test]
    public async Task AStringReadsBackAsTheMemberItStandsFor()
    {
        var json = Serialize(new("Active", new NodeValue(new MemberNode(["Active"]))));
        var member = Deserialize("[\"Active\"]").Members.Single();

        using (Assert.Multiple())
        {
            await Assert.That(member.Name).IsEqualTo("Active");
            await Assert.That(member.Value is NodeValue {Node: MemberNode {Path: ["Active"]}}).IsTrue().Because("the string stands for a member reading the path it names");
            // And the trip closes: what the short form reads back to writes back out as the short form.
            await Assert.That(ScryJson.Serialize(ScryJson.DeserializeRequest(json))).IsEqualTo(json);
        }
    }

    // The three shapes that keep the object form: a member renamed away from what it reads, one
    // reaching through a navigation, and one that is not a member read at all.
    [Test]
    [MethodDataSource(nameof(ObjectFormCases))]
    public async Task AMemberThatDoesNotReadItsOwnNameTravelsAsAnObject(ProjectionMember member) =>
        await Assert.That(Serialize(member)).Contains("\"name\":");

    public static IEnumerable<ProjectionMember> ObjectFormCases()
    {
        yield return new("IsActive", new NodeValue(new MemberNode(["Active"])));
        yield return new("Name", new NodeValue(new MemberNode(["Manager", "Name"])));
        yield return new("Upper", new NodeValue(new CallNode(KnownFunction.StringToUpper, new MemberNode(["Name"]), [])));
    }

    // The canonicity guard. Both spellings deserializing would make two requests meaning the same thing
    // two different sets of bytes, which is what the ETag and the request fingerprint key off.
    [Test]
    public async Task TheObjectSpellingOfAMemberReadingItsOwnNameIsRefused()
    {
        var exception = Assert.ThrowsExactly<ScryWireException>(
            () => Deserialize("""[{"name":"Active","value":{"$type":"node","node":{"$type":"member","path":"Active"}}}]"""));

        await Assert.That(exception.Message).Contains("""is written as a string: "Active".""");
    }

    // The same member one level down, so the refusal is known to reach through a nested projection
    // rather than only applying to the members the pipeline names directly.
    [Test]
    public void TheObjectSpellingIsRefusedInsideANestedProjection() =>
        Assert.ThrowsExactly<ScryWireException>(
            () => Deserialize(
                """
                [{"name":"Department","value":{"$type":"nested","path":"Department","projection":{"members":[{"name":"Name","value":{"$type":"node","node":{"$type":"member","path":"Name"}}}]}}}]
                """));

    [Test]
    public void ABlankMemberNameIsRefused() =>
        Assert.ThrowsExactly<ScryWireException>(() => Deserialize("[\" \"]"));

    // The object spelling is held to the same rule: a member is named, or it is refused.
    [Test]
    public void ABlankObjectMemberNameIsRefused() =>
        Assert.ThrowsExactly<ScryWireException>(() => Deserialize("""[{"name":" ","value":{"$type":"node","node":{"$type":"member","path":"Id"}}}]"""));

    // Every name is camel-cased when a row is written, so two that differ only in their leading case
    // would land on one key — a row the client's own reader refuses as carrying a name twice.
    [Test]
    public async Task TwoNamesARowWritesAsOneAreRefused()
    {
        var exception = Assert.ThrowsExactly<ScryWireException>(
            () => Deserialize("""["Name",{"name":"NAME","value":{"$type":"node","node":{"$type":"member","path":"Id"}}}]"""));

        await Assert.That(exception.Message).Contains("'Name' and 'NAME'");
    }

    [Test]
    public void AMemberMissingItsValueIsRefused() =>
        Assert.ThrowsExactly<ScryWireException>(() => Deserialize("""[{"name":"Active"}]"""));

    [Test]
    public void AMemberThatIsNeitherAStringNorAnObjectIsRefused() =>
        Assert.ThrowsExactly<ScryWireException>(() => Deserialize("[7]"));

    [return: Json]
    static string Serialize(ProjectionMember member) =>
        ScryJson.Serialize(QueryRequest.Create("Employee", [new SelectOp(new([member]))]));

    static Projection Deserialize(string members) =>
        ScryJson.DeserializeRequest(
                $$$"""
                   {"version":1,"root":"Employee","pipeline":[{"$type":"select","projection":{"members":{{{members}}}}}]}
                   """)
            .Pipeline
            .OfType<SelectOp>()
            .Single()
            .Projection;
}
