using System.Net.Http.Json;
using Scry.Linq;

public class SessionTests
{
    [Test]
    public async Task ThePersonasOffered()
    {
        var app = await SharedApp.Instance;
        var personas = await new SessionClient(app.Anonymous()).Personas();

        await Verify(personas);
    }

    [Test]
    public async Task EveryPersonaCanSignIn()
    {
        var app = await SharedApp.Instance;
        var sessions = new List<Session>();
        foreach (var persona in Brindle.Server.Personas.All)
        {
            var desk = await app.As(persona.Login);
            sessions.Add(desk.Session);

            // What the server says on a later request is what the sign-in said: the cookie carries it.
            var current = await new SessionClient(desk.Http).Current();
            await Assert.That(current).IsEqualTo(desk.Session);
        }

        await Verify(sessions);
    }

    [Test]
    public async Task NobodyIsSignedInUntilTheySignIn()
    {
        var app = await SharedApp.Instance;
        var current = await new SessionClient(app.Anonymous()).Current();

        await Assert.That(current).IsNull();
    }

    [Test]
    public async Task ANameNobodyHasIsRefused()
    {
        var app = await SharedApp.Instance;
        using var response = await app.Anonymous().PostAsJsonAsync("api/session", new {login = "mallory"});

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task SomeoneWhoHasLeftCannotSignIn()
    {
        // Ruth is in the staff table, and marked as no longer active.
        var app = await SharedApp.Instance;
        using var response = await app.Anonymous().PostAsJsonAsync("api/session", new {login = "ruth"});

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task SigningOutEndsTheSession()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");
        var session = new SessionClient(desk.Http);

        await session.SignOut();

        await Assert.That(await session.Current()).IsNull();
        var refused = await Assert.ThrowsAsync<ScryRequestException>(() => desk.Query.Claim.CountAsync());
        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task AQueryWithNoSignInIsRefusedBeforeItRuns()
    {
        var app = await SharedApp.Instance;
        var query = new ScryQuery(ScryClient.ForHttp(app.Anonymous(), ApiHost.QueryRoute));

        var refused = await Assert.ThrowsAsync<ScryRequestException>(() => query.Region.CountAsync());

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }
}
