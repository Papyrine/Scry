/// <summary>
/// What the gateway answers itself, as against what it passes on: the staff app's files, each with
/// the policy that says what a browser may do with them.
/// </summary>
public class GatewayTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    // begin-snippet: brindlePolicySent
    [Test]
    [Arguments("")]
    [Arguments("claims/41")]
    [Arguments("css/app.css")]
    public async Task EverythingTheGatewayServesCarriesThePolicy(string path)
    {
        // The app's first page, a deep link answered with that page, and a file.
        using var client = Topology.Client(Topology.Url, new());

        using var response = await client.GetAsync(path);

        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(policy).Contains("default-src 'self'");
        await Assert.That(policy).Contains("script-src 'self' 'wasm-unsafe-eval'");
        await Assert.That(policy).Contains("style-src 'self'");
        await Assert.That(policy).Contains("frame-ancestors 'none'");

        // The two words that would undo it.
        await Assert.That(policy).DoesNotContain("unsafe-inline");
        await Assert.That(policy).DoesNotContain("'unsafe-eval'");
        await Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
    }
    // end-snippet

    [Test]
    public async Task WhatANodeAnsweredIsPassedOnAsItCame()
    {
        // The policy is about pages. An answer from the API is a node's own, and the gateway adds
        // nothing to it.
        using var client = Topology.Client(Topology.Url, new());

        using var response = await client.GetAsync("api/personas");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Headers.Contains("Brindle-Node")).IsTrue();
        await Assert.That(response.Headers.Contains("Content-Security-Policy")).IsFalse();
    }
}
