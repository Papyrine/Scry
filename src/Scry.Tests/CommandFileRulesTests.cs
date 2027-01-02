// Linked into the server, the client and the generator, each of which this project can see into: tested as
// the server's, the one whose word is final.
extern alias server;
using Rules = server::CommandFileRules;

/// <summary>
/// What is refused of a file by what its sender says of it: a name that is more than a name, or reads as
/// something it is not, and a content type that is not one or that its property does not take.
/// </summary>
public class CommandFileRulesTests
{
    // A name is what somebody called a file, and is shown to somebody else: refused where it is more than
    // a name, or reads as something it is not, and taken as it is otherwise.
    [Test]
    [Arguments("lease.pdf", true)]
    [Arguments("Lease (signed) \u2013 v2, final.pdf", true)]
    [Arguments("\u05d7\u05d5\u05d6\u05d4.pdf", true)]
    [Arguments("\ud83d\udcc4.pdf", true)]
    [Arguments("CON", true)]
    [Arguments("a:b", true)]
    [Arguments("", false)]
    [Arguments("   ", false)]
    [Arguments(".", false)]
    [Arguments("..", false)]
    [Arguments("../lease.pdf", false)]
    [Arguments("..\\lease.pdf", false)]
    [Arguments("/etc/passwd", false)]
    [Arguments("C:\\lease.pdf", false)]
    [Arguments("lease.pdf\0.png", false)]
    [Arguments("lease.pdf\r\nScry-File: cover", false)]
    [Arguments("lease\u202efdp.exe", false)]
    [Arguments("lease\u2066.pdf", false)]
    [Arguments("lease\u2028.pdf", false)]
    [Arguments("lease\u0085.pdf", false)]
    [Arguments("lease\ud83d.pdf", false)]
    [Arguments("lease\udcc4.pdf", false)]
    public async Task ANameIsOneSegmentThatReadsAsItIs(string name, bool taken)
    {
        var refusal = Rules.Refusal("Scan", 10, [], name, "text/plain", 1);

        using (Assert.Multiple())
        {
            await Assert.That(refusal is null).IsEqualTo(taken);
            await Assert.That(Rules.Refusal("Scan", 10, [], new('n', 255), "text/plain", 1)).IsNull();
            await Assert.That(Rules.Refusal("Scan", 10, [], new('n', 256), "text/plain", 1)).IsNotNull();
        }
    }

    // Whatever a name holds it is answered with a refusal or taken whole, and a refusal never repeats it.
    [Test]
    public async Task AHostileNameIsNeverRepeated()
    {
        foreach (var name in NaughtyStrings.TheNaughtyStrings.All)
        {
            var refusal = Rules.Refusal("Scan", 10, [], name, "text/plain", 1);
            if (refusal is not null)
            {
                await Assert.That(refusal).IsEqualTo("The name of the file 'Scan' is not one that can be taken. A name is at most 255 characters, and holds no slash and no control character.");
            }
            else
            {
                await Assert.That(name.AsSpan().ContainsAny('/', '\\', '\n')).IsFalse();
            }
        }
    }

    [Test]
    [Arguments("image/png", true)]
    [Arguments("IMAGE/PNG", true)]
    [Arguments("application/pdf", true)]
    [Arguments("application/pdfx", false)]
    [Arguments("text/plain", false)]
    [Arguments("image/*", false)]
    [Arguments("image/", false)]
    [Arguments("/png", false)]
    [Arguments("image", false)]
    [Arguments("", false)]
    [Arguments("image/png; charset=utf-8", false)]
    [Arguments("image/png\r\nX: y", false)]
    [Arguments("image/png/x", false)]
    [Arguments("imagex/png", false)]
    public async Task AContentTypeIsOneThePropertyTakes(string contentType, bool taken) =>
        await Assert.That(Rules.Refusal("Scan", 10, ["application/pdf", "image/*"], "lease", contentType, null) is null).IsEqualTo(taken);
}
