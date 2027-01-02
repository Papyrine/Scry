/// <summary>What a comment can be read for.</summary>
enum DocKind
{
    Model,
    Enum,
    Command,
    Result,
    Capability
}

/// <summary>
/// A type a client can see, as a reader of the model hands it over: what it is described as, and where
/// its comment is.
/// </summary>
/// <param name="Kind">What it is described as.</param>
/// <param name="Name">The name it is described by, unique within its kind: a query model's, a command's.</param>
/// <param name="Id">The compiler's id for it: <c>T:Namespace.Type</c>.</param>
/// <param name="Shown">The name a comment that refers to it is given.</param>
/// <param name="Members">The members a client can see of it, and no others.</param>
/// <param name="Base">The id of the nearest base a client can see, or null.</param>
sealed record DocSubject(
    DocKind Kind,
    string Name,
    string Id,
    string Shown,
    IReadOnlyList<DocMember> Members,
    string? Base = null);

/// <summary>A member a client can see, and the compiler's ids for its declarations.</summary>
/// <param name="Name">The name a client reads it by.</param>
/// <param name="Ids">
/// Its own declaration first, then each it overrides, then each it implements on an interface: the order
/// a comment is looked for in.
/// </param>
sealed record DocMember(string Name, IReadOnlyList<string> Ids);

/// <summary>
/// The summaries a model's documentation file has for the types and members a client can see, as plain
/// text.
/// </summary>
/// <remarks>
/// <para>
/// Compiled into the source generator and the server, which find the same types and members by different
/// means and have to carry the same text for them. Each hands over what is visible and takes back text,
/// so the rules of what may be carried are in one place.
/// </para>
/// <para>
/// Only what is handed over is ever looked up, and a reference to anything else is written as an
/// ellipsis: a comment is written for those who can read the model, and is read by those who cannot.
/// </para>
/// </remarks>
sealed class DocSummaries
{
    const char hidden = '…';

    // Far past what a comment nests to, and well short of what a stack holds. What is deeper is left out.
    const int deepest = 64;

    Dictionary<string, XElement> comments;
    Dictionary<string, Target> visible = new(StringComparer.Ordinal);
    Dictionary<(DocKind Kind, string Name, string? Member), string> summaries = new();

    DocSummaries(Dictionary<string, XElement> comments, IReadOnlyList<DocSubject> subjects)
    {
        this.comments = comments;

        // In one order however they were found: where one class is two things a client can see, which of
        // them a reference to it means is the last, and has to be the same one on every side.
        subjects =
        [
            .. subjects
                .OrderBy(_ => _.Kind)
                .ThenBy(_ => _.Name, StringComparer.Ordinal)
        ];
        foreach (var subject in subjects)
        {
            Show(subject.Id, new(subject, null));
            foreach (var member in subject.Members)
            {
                foreach (var id in member.Ids)
                {
                    Show(id, new(subject, member, id));
                }
            }
        }

        foreach (var subject in subjects)
        {
            if (Read(subject, null, depth: 0) is { } summary)
            {
                summaries[(subject.Kind, subject.Name, null)] = summary;
            }

            foreach (var member in subject.Members)
            {
                if (Read(subject, member, depth: 0) is { } described)
                {
                    summaries[(subject.Kind, subject.Name, member.Name)] = described;
                }
            }
        }
    }

    /// <summary>
    /// Reads the file, or answers null where there is none, or none that can be read: a comment changes
    /// nothing a client does, so nothing is failed for want of one.
    /// </summary>
    /// <param name="path">The documentation file the compiler wrote, whether or not it is there.</param>
    /// <param name="subjects">Asked for only where there is a file, since finding them walks the model.</param>
    public static DocSummaries? Read(string path, Func<IReadOnlyList<DocSubject>> subjects)
    {
        if (Load(path) is not {Count: > 0} comments)
        {
            return null;
        }

        return new(comments, subjects());
    }

    /// <summary>The summary of a type, or null where it has none.</summary>
    public string? Of(DocKind kind, string name) =>
        summaries.TryGetValue((kind, name, null), out var summary) ? summary : null;

    /// <summary>The summary of a member, or null where it has none.</summary>
    public string? Of(DocKind kind, string name, string member) =>
        summaries.TryGetValue((kind, name, member), out var summary) ? summary : null;

    /// <summary>
    /// The summaries of a type's members in the order given, empty for one that has none, or null where
    /// none has.
    /// </summary>
    public IReadOnlyList<string>? Of(DocKind kind, string name, IEnumerable<string> members)
    {
        var all = members
            .Select(_ => Of(kind, name, _) ?? "")
            .ToList();
        if (all.All(_ => _.Length == 0))
        {
            return null;
        }

        return all;
    }

    // Whole or not at all: a file cut short would otherwise read as a model documented only in part.
    static Dictionary<string, XElement>? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            // A DTD is refused and no address is followed, so a file can have nothing read but itself.
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(
                stream,
                new()
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
            var comments = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var member in XDocument.Load(reader).Root?.Element("members")?.Elements("member") ?? [])
            {
                if (member.Attribute("name")?.Value is { } id)
                {
                    comments[id] = member;
                }
            }

            return comments;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // A declaration several types share, such as a base's that is not itself opted in, is nobody's in
    // particular, so it is shown by its own name alone.
    void Show(string id, Target target)
    {
        if (visible.TryGetValue(id, out var existing))
        {
            target = target with
            {
                Shared = existing.Shared || existing.Subject.Shown != target.Subject.Shown
            };
        }

        visible[id] = target;
    }

    // From one of the member's declarations onwards, or from the first.
    string? Read(DocSubject subject, DocMember? member, int depth, string? from = null)
    {
        if (depth > deepest)
        {
            return null;
        }

        if (member is null)
        {
            return ReadType(subject, depth);
        }

        foreach (var id in member.Ids.SkipWhile(_ => from is not null && _ != from))
        {
            if (!comments.TryGetValue(id, out var comment))
            {
                continue;
            }

            if (comment.Element("summary") is { } summary)
            {
                return Text(summary, subject);
            }

            if (comment.Element("inheritdoc") is not { } inherit)
            {
                return null;
            }

            // With nothing named, what it inherits is the next declaration along.
            if (inherit.Attribute("cref")?.Value is { } named)
            {
                return Inherited(inherit, named, depth);
            }
        }

        return null;
    }

    // A type that says nothing has no comment: its base's says what the base is.
    string? ReadType(DocSubject subject, int depth)
    {
        if (!comments.TryGetValue(subject.Id, out var comment))
        {
            return null;
        }

        if (comment.Element("summary") is { } summary)
        {
            return Text(summary, subject);
        }

        if (comment.Element("inheritdoc") is { } inherit &&
            (inherit.Attribute("cref")?.Value ?? subject.Base) is { } named)
        {
            return Inherited(inherit, named, depth);
        }

        return null;
    }

    // Only from what a client can see: the comment of anything else is not for it.
    string? Inherited(XElement inherit, string id, int depth)
    {
        if (inherit.Attribute("path")?.Value is { } path &&
            path.IndexOf("summary", StringComparison.Ordinal) < 0)
        {
            return null;
        }

        if (!visible.TryGetValue(id, out var target))
        {
            return null;
        }

        return Read(target.Subject, target.Member, depth + 1, target.Id);
    }

    string? Text(XElement summary, DocSubject subject)
    {
        var paragraphs = new List<StringBuilder> {new()};
        Append(summary, paragraphs, subject, depth: 0);
        var text = string.Join("\n", paragraphs.Select(_ => DocText.Line(_.ToString())).Where(_ => _.Length > 0));
        if (text.Length == 0)
        {
            return null;
        }

        return text;
    }

    void Append(XElement element, List<StringBuilder> paragraphs, DocSubject subject, int depth)
    {
        if (depth > deepest)
        {
            return;
        }

        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    paragraphs[^1].Append(text.Value);
                    break;
                case XElement child:
                    AppendElement(child, paragraphs, subject, depth + 1);
                    break;
            }
        }
    }

    void AppendElement(XElement element, List<StringBuilder> paragraphs, DocSubject subject, int depth)
    {
        switch (element.Name.LocalName)
        {
            case "para":
                paragraphs.Add(new());
                Append(element, paragraphs, subject, depth);
                paragraphs.Add(new());
                break;
            case "br":
                paragraphs.Add(new());
                break;
            case "item":
                paragraphs.Add(new("- "));
                AppendItem(element, paragraphs, subject, depth);
                paragraphs.Add(new());
                break;
            case "listheader":
                paragraphs.Add(new());
                AppendItem(element, paragraphs, subject, depth);
                paragraphs.Add(new());
                break;
            case "see" or "seealso":
                // What is written between the tags is the author's text, and is what would be shown.
                if (element.Value.Trim().Length > 0)
                {
                    Append(element, paragraphs, subject, depth);
                }
                else
                {
                    paragraphs[^1].Append(Reference(element, subject));
                }

                break;
            case "paramref":
                var parameter = element.Attribute("name")?.Value;
                paragraphs[^1].Append(subject.Members.Any(_ => _.Name == parameter) ? parameter : $"{hidden}");
                break;
            case "typeparamref":
                paragraphs[^1].Append(hidden);
                break;
            default:
                Append(element, paragraphs, subject, depth);
                break;
        }
    }

    // A term and what it means are written 'term: meaning', and an item with neither is its own text.
    void AppendItem(XElement item, List<StringBuilder> paragraphs, DocSubject subject, int depth)
    {
        var term = item.Element("term");
        var description = item.Element("description");
        if (term is null || description is null)
        {
            Append(item, paragraphs, subject, depth);
            return;
        }

        Append(term, paragraphs, subject, depth);
        paragraphs[^1].Append(": ");
        Append(description, paragraphs, subject, depth);
    }

    string Reference(XElement element, DocSubject subject)
    {
        if (element.Attribute("cref")?.Value is { } id)
        {
            return Name(id, subject);
        }

        return element.Attribute("langword")?.Value ??
               element.Attribute("href")?.Value ??
               "";
    }

    // What a client knows the thing by. Anything it cannot see, and anything the compiler could not
    // resolve ('!:…'), loses its name: nobody can say of the second that it is not one of the first.
    string Name(string id, DocSubject subject)
    {
        if (!visible.TryGetValue(id, out var target))
        {
            return Framework(id) ?? $"{hidden}";
        }

        if (target.Member is not { } member)
        {
            return target.Subject.Shown;
        }

        if (target.Shared ||
            target.Subject.Shown == subject.Shown)
        {
            return member.Name;
        }

        return $"{target.Subject.Shown}.{member.Name}";
    }

    // The types a member can have keep their names, and so does a property or field of one, such as
    // DateTime.MinValue. Listed rather than taken from the namespace, which a model can declare types in.
    static string? Framework(string id)
    {
        const string system = ":System.";
        if (id.Length < 2 ||
            string.CompareOrdinal(id, 1, system, 0, system.Length) != 0)
        {
            return null;
        }

        var parts = id[(1 + system.Length)..].Split('.');
        if (!frameworkTypes.TryGetValue(parts[0], out var type))
        {
            return null;
        }

        return (id[0], parts.Length) switch
        {
            ('T', 1) => type,
            ('P' or 'F', 2) => $"{type}.{parts[1]}",
            _ => null
        };
    }

    static Dictionary<string, string> frameworkTypes = new(StringComparer.Ordinal)
    {
        ["Boolean"] = "bool",
        ["Byte"] = "byte",
        ["Char"] = "char",
        ["DateOnly"] = "DateOnly",
        ["DateTime"] = "DateTime",
        ["DateTimeOffset"] = "DateTimeOffset",
        ["Decimal"] = "decimal",
        ["Double"] = "double",
        ["Guid"] = "Guid",
        ["Int16"] = "short",
        ["Int32"] = "int",
        ["Int64"] = "long",
        ["SByte"] = "sbyte",
        ["Single"] = "float",
        ["String"] = "string",
        ["TimeOnly"] = "TimeOnly",
        ["TimeSpan"] = "TimeSpan",
        ["UInt16"] = "ushort",
        ["UInt32"] = "uint",
        ["UInt64"] = "ulong"
    };

    /// <summary>What an id names: a type, or a member of one by one of its declarations.</summary>
    readonly record struct Target(DocSubject Subject, DocMember? Member, string? Id = null, bool Shared = false);
}
