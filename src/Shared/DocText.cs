/// <summary>
/// A comment's text as Scry carries it: plain text, one line to a paragraph, and nothing in it that
/// could be read as anything but text. The one place it is written back out as C#.
/// </summary>
/// <remarks>
/// Compiled into the source generator, which writes comments into a client, and into the explorer, which
/// writes them into the model it compiles in the browser. The explorer's come from a description it was
/// sent, so what is written is cleaned here and not trusted to have been.
/// </remarks>
static class DocText
{
    /// <summary>
    /// The text with every run of whitespace made one space, and each line kept as a line. Lines with
    /// nothing in them are left out.
    /// </summary>
    public static string Clean(string text) =>
        string.Join("\n", text.Split('\n').Select(Line).Where(_ => _.Length > 0));

    /// <summary>
    /// One line of text. U+0085, U+2028 and U+2029 end a line of C# and are ordinary characters in XML,
    /// so left in they would end the comment and have the rest compiled. They are whitespace here with
    /// the rest. Control characters, lone surrogates, and the bidirectional controls that have source
    /// read in another order than it is compiled in are left out.
    /// </summary>
    public static string Line(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch))
            {
                space = builder.Length > 0;
                continue;
            }

            var pair = char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (!pair && !IsText(ch))
            {
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(ch);
            if (pair)
            {
                i++;
                builder.Append(text[i]);
            }
        }

        return builder.ToString();
    }

    static bool IsText(char ch) =>
        !char.IsControl(ch) &&
        !char.IsSurrogate(ch) &&
        // The embeddings, overrides and isolates, and the two that close them.
        ch is not (>= '\u202A' and <= '\u202E') &&
        ch is not (>= '\u2066' and <= '\u2069') &&
        // A byte-order mark, and the two values that are never characters and that XML refuses.
        ch is not ('\uFEFF' or '\uFFFE' or '\uFFFF');

    /// <summary>
    /// Writes the text as an element of a C# documentation comment: on one line where it is one
    /// paragraph, and otherwise a <c>para</c> to each. Writes nothing for text with nothing in it.
    /// </summary>
    public static void AppendElement(StringBuilder builder, string indent, string element, string text)
    {
        var paragraphs = Clean(text).Split('\n');
        if (paragraphs.Length == 1)
        {
            if (paragraphs[0].Length > 0)
            {
                builder.AppendLine($"{indent}/// <{element}>{Escape(paragraphs[0])}</{element}>");
            }

            return;
        }

        builder.AppendLine($"{indent}/// <{element}>");
        foreach (var paragraph in paragraphs)
        {
            builder.AppendLine($"{indent}/// <para>{Escape(paragraph)}</para>");
        }

        builder.AppendLine($"{indent}/// </{element}>");
    }

    static string Escape(string text) =>
        text
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;");
}
