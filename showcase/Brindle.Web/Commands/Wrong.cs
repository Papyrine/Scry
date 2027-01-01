namespace Brindle.Web.Commands;

/// <summary>What ties a box to what the server said of it, so that whoever is in the box is told.</summary>
static class Wrong
{
    public static IReadOnlyDictionary<string, object> Of(string id, string? error)
    {
        var attributes = new Dictionary<string, object>
        {
            ["id"] = id
        };
        if (error is not null)
        {
            attributes["aria-invalid"] = "true";
            attributes["aria-describedby"] = ErrorId(id);
        }

        return attributes;
    }

    public static string ErrorId(string id) => $"{id}-error";
}
