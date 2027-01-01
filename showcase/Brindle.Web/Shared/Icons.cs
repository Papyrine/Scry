using IconifyBundle;

namespace Brindle.Web.Shared;

/// <summary>
/// How the app draws an icon. Every one is a picture beside words that say the same, or on a control
/// that has a name of its own, so a screen reader is told to pass over all of them.
/// </summary>
static class Icons
{
    public static MarkupString Draw(this Icon icon, int size) =>
        new(icon.ToMarkup(size, size).Value.Replace("<svg ", "<svg aria-hidden=\"true\" ", StringComparison.Ordinal));
}
