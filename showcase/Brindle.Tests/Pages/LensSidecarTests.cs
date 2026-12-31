/// <summary>
/// Scry's own debug panel, which the staff app carries while the Lens is on and at no other time.
/// </summary>
public class LensSidecarTests
{
    [Test]
    public async Task ItIsThereOnlyWhileTheLensIsOn()
    {
        await using var context = await PageHost.SignedIn("priya");
        var sidecar = context.Render<LensSidecar>();
        var toggle = context.Render<LensToggle>();

        // Absent, and not merely closed: a sidecar that is there listens for its shortcut.
        await Assert.That(sidecar.FindComponents<ScrySidecar>().Count).IsEqualTo(0);

        await toggle.Find(".lens-toggle").ClickAsync(new());
        await Assert.That(sidecar.FindComponents<ScrySidecar>().Count).IsEqualTo(1);

        // Closed until the shortcut is pressed, and with no button in the corner to say it is there.
        sidecar.MarkupMatches("");

        await toggle.Find(".lens-toggle").ClickAsync(new());
        await Assert.That(sidecar.FindComponents<ScrySidecar>().Count).IsEqualTo(0);
    }
}
