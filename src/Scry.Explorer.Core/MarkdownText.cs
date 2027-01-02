namespace Scry;

/// <summary>Plain text, written so that markdown shows it as it is.</summary>
public static class MarkdownText
{
    /// <summary>
    /// Escapes the text, with each of its lines a paragraph. Markdown takes a backslash before any ASCII
    /// punctuation for the character itself, so every one is given one: what the editor's hover is handed
    /// came from a server, and a link or an image in it would otherwise be one.
    /// </summary>
    public static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\n')
            {
                builder.Append("\n\n");
                continue;
            }

            if (char.IsAscii(ch) &&
                (char.IsPunctuation(ch) || char.IsSymbol(ch)))
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }
}
