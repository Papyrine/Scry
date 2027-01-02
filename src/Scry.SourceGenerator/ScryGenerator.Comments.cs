namespace Scry;

public partial class ScryGenerator
{
    /// <summary>
    /// The comment of something the model declares: the model's own where it has one, with what the
    /// generator says of it beneath, and otherwise what the generator says alone.
    /// </summary>
    /// <param name="summary">What the model says, as plain text, or null.</param>
    /// <param name="generated">What the generator says, as it is written in a comment already.</param>
    /// <param name="indent">What each line starts with.</param>
    static string Described(string? summary, string generated, string indent = "")
    {
        if (summary is null)
        {
            return $"{indent}/// <summary>{generated}</summary>{Environment.NewLine}";
        }

        return $"{Comment(summary, indent)}{indent}/// <remarks>{generated}</remarks>{Environment.NewLine}";
    }

    /// <summary>The comment of something the generator has nothing of its own to say of: the model's, or none.</summary>
    static string Comment(string? summary, string indent = "") =>
        Element("summary", summary, indent);

    /// <summary>
    /// The model's comment on what a generated member is about rather than is: a command, for the member
    /// saying whether it may be sent. What the member itself answers is its summary, above this.
    /// </summary>
    static string About(string? summary, string indent = "") =>
        Element("remarks", summary, indent);

    static string Element(string element, string? text, string indent)
    {
        if (text is null)
        {
            return "";
        }

        var builder = new StringBuilder();
        DocText.AppendElement(builder, indent, element, text);
        return builder.ToString();
    }

    // What a capability member answers for is a command or a capability, under one set of names.
    static string? SummaryOf(string name, ModelExtract extract) =>
        extract.Commands.FirstOrDefault(_ => _.Name == name).Summary ??
        extract.Capabilities.FirstOrDefault(_ => _.Name == name).Summary;
}
