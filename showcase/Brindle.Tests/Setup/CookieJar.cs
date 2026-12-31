/// <summary>
/// Keeps the cookies a test server sets and sends them back, as a browser would. A test server's own
/// handler does neither, and the sign-in is a cookie.
/// </summary>
sealed class CookieJar(HttpMessageHandler inner) :
    DelegatingHandler(inner)
{
    readonly CookieContainer cookies = new();

    /// <summary>What the browser holds, for a test to take something from it.</summary>
    public CookieContainer Held => cookies;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var address = request.RequestUri!;
        var held = cookies.GetCookieHeader(address);
        if (held.Length > 0)
        {
            request.Headers.Add("Cookie", held);
        }

        var response = await base.SendAsync(request, cancel);
        if (response.Headers.TryGetValues("Set-Cookie", out var set))
        {
            foreach (var cookie in set)
            {
                cookies.SetCookies(address, cookie);
            }
        }

        return response;
    }
}
