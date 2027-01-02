using NaughtyStrings;

/// <summary>
/// The model's comments in the explorer: beside a completion, under a hover and in the schema pane, each
/// found in the description by what the editor is pointing at, and shown as the text they are.
/// </summary>
public class ModelCommentTests
{
    static ScryIntrospection introspection = new(
        ScryIntrospection.CurrentVersion,
        MaxPageSize: 200,
        Sources:
        [
            new("Product", "Entity", "ProductQueryModel"),
            new("Category", "Entity", "CategoryQueryModel")
        ],
        Types:
        [
            new("ItemQueryModel",
            [
                new("Name", "string", NeedsNullDefault: true, IsNavigation: false)
                {
                    Summary = "What it is called."
                }
            ]),
            new("ProductQueryModel",
            [
                new("Price", "decimal", NeedsNullDefault: false, IsNavigation: false)
                {
                    Summary = "What it costs.\nTax is not in it."
                },
                new("Status", "Status", NeedsNullDefault: false, IsNavigation: false),
                new("class", "string", NeedsNullDefault: true, IsNavigation: false)
                {
                    Summary = "What kind it is."
                },
                new("Category", "CategoryQueryModel?", NeedsNullDefault: false, IsNavigation: true)
                {
                    Summary = "What it is filed under."
                },
                new("CanReprice", "bool", NeedsNullDefault: false, IsNavigation: false)
                {
                    IsCapability = true,
                    Command = "Reprice"
                },
                new("CanRetire", "bool", NeedsNullDefault: false, IsNavigation: false)
                {
                    IsCapability = true,
                    Command = "Retire"
                }
            ])
            {
                Base = "ItemQueryModel",
                Summary = "Something for sale."
            },
            new("CategoryQueryModel",
            [
                // Named as Product's is, with nothing said of it.
                new("Price", "decimal", NeedsNullDefault: false, IsNavigation: false)
            ])
        ],
        Enums:
        [
            new("Status", ["Listed", "Held"])
            {
                Summary = "Where it has got to.",
                Summaries = ["For sale.", ""]
            }
        ])
    {
        Commands =
        [
            new("Reprice", [])
            {
                Target = "Product",
                Summary = "Changes what it costs."
            },
            new("Retire", [])
            {
                Target = "Product"
            }
        ],
        SchemaStamp = "comments"
    };

    static IReadOnlyList<MetadataReference> scryReferences =
    [
        MetadataReference.CreateFromFile(typeof(ScryClient).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(QueryRequest).Assembly.Location)
    ];

    static RoslynWorkspace workspace =
        RoslynWorkspace.Create(ModelSynthesizer.Synthesize(introspection), scryReferences, new(introspection));

    [Test]
    [Arguments("Query.", "Product", "Something for sale.")]
    [Arguments("Query.", "Category", null)]
    [Arguments("Query.Product.Where(_ => _.", "Price", "What it costs.\nTax is not in it.")]
    // Declared by a base, and said of it there.
    [Arguments("Query.Product.Where(_ => _.", "Name", "What it is called.")]
    [Arguments("Query.Product.Where(_ => _.", "Status", null)]
    [Arguments("Query.Product.Where(_ => _.", "@class", "What kind it is.")]
    [Arguments("Query.Product.Where(_ => _.", "CanReprice", "Reprice: Changes what it costs.")]
    [Arguments("Query.Product.Where(_ => _.", "CanRetire", null)]
    [Arguments("Query.Product.Where(_ => _.Pr", "Price", "What it costs.\nTax is not in it.")]
    [Arguments("Query.Product.Where(_ => _.Category!.", "Price", null)]
    [Arguments("Query.Product.Where(_ => _.Category?.", "Price", null)]
    [Arguments("Query.Product.Where(_ => _.Status == Status.", "Listed", "For sale.")]
    [Arguments("Query.Product.Where(_ => _.Status == Status.", "Held", null)]
    [Arguments("Query.Product.Where(_ => _.Status == St", "Status", "Where it has got to.")]
    // Another type's member, by a name the model has too.
    [Arguments("Query.Product.Where(_ => new { Price = 1 }.", "Price", null)]
    public async Task ACompletionHasWhatTheModelSaysOfIt(string code, string label, string? summary)
    {
        var completions = await workspace.CompleteAsync(code, code.Length);

        await Assert.That(completions.Single(_ => _.Label == label).Summary).IsEqualTo(summary);
    }

    [Test]
    [Arguments("Query.|Product", "Something for sale.")]
    [Arguments("Query.|Category", null)]
    [Arguments("Query.Product.Where(_ => _.|Price > 1)", "What it costs.\nTax is not in it.")]
    [Arguments("Query.Product.Where(_ => _.|Name == null)", "What it is called.")]
    [Arguments("Query.Product.Where(_ => _.|Status == Status.Listed)", null)]
    [Arguments("Query.Product.Where(_ => _.Status == |Status.Listed)", "Where it has got to.")]
    [Arguments("Query.Product.Where(_ => _.Status == Status.|Listed)", "For sale.")]
    [Arguments("Query.Product.Where(_ => _.|CanReprice)", "Reprice: Changes what it costs.")]
    [Arguments("Query.Product.Where(_ => _.Name.|Length > 1)", null)]
    [Arguments("Query.Product.Select(_ => new { _.Price }).Where(_ => _.|Price > 1)", null)]
    public async Task AHoverHasWhatTheModelSaysOfIt(string code, string? summary)
    {
        var at = code.IndexOf('|');

        var hover = await workspace.GetHoverAsync(code.Remove(at, 1), at + 1);

        using (Assert.Multiple())
        {
            await Assert.That(hover!.Text).IsNotEmpty();
            await Assert.That(hover.Summary).IsEqualTo(summary);
        }
    }

    // A server that describes none is asked nothing more than it was, and the pane has nothing to show.
    [Test]
    public async Task ADescriptionWithoutThemHasNone()
    {
        var plain = new SchemaIndex(
            introspection with
            {
                Types = [.. introspection.Types.Select(type => type with {Summary = null, Members = [.. type.Members.Select(member => member with {Summary = null})]})],
                Enums = [.. introspection.Enums.Select(enumeration => enumeration with {Summary = null, Summaries = null})],
                Commands = [.. introspection.Commands.Select(command => command with {Summary = null})]
            });
        using var without = RoslynWorkspace.Create(ModelSynthesizer.Synthesize(plain.Introspection), scryReferences, plain);

        const string code = "Query.Product.Where(_ => _.";
        var completions = await without.CompleteAsync(code, code.Length);

        using (Assert.Multiple())
        {
            await Assert.That(new SchemaIndex(introspection).HasSummaries).IsTrue();
            await Assert.That(plain.HasSummaries).IsFalse();
            await Assert.That(completions.All(_ => _.Summary is null)).IsTrue();
        }
    }

    // What the explorer compiles is made from a description it was sent, so a comment is left out of it
    // and not only written carefully.
    [Test]
    public async Task ACommentIsNeverCompiled()
    {
        const string hostile = "*/ }\u2028public class Injected { }";
        var description = introspection with
        {
            Types = [.. introspection.Types.Select(type => type with {Summary = hostile, Members = [.. type.Members.Select(member => member with {Summary = hostile})]})],
            Enums = [.. introspection.Enums.Select(enumeration => enumeration with {Summary = hostile, Summaries = [hostile, hostile]})]
        };

        using (Assert.Multiple())
        {
            await Assert.That(ModelSynthesizer.Synthesize(description)).IsEqualTo(ModelSynthesizer.Synthesize(introspection));
            await Assert.That(ModelSynthesizer.Synthesize(description, executable: true)).IsEqualTo(ModelSynthesizer.Synthesize(introspection, executable: true));
            await Assert.That(ModelSynthesizer.Synthesize(description)).DoesNotContain("Injected");
        }
    }

    // The editor reads a hover as markdown. Each of these would be something other than itself there.
    [Test]
    [Arguments("![x](https://example.com/seen.png)", @"\!\[x\]\(https\:\/\/example\.com\/seen\.png\)")]
    [Arguments("<img src=x onerror=alert(1)>", @"\<img src\=x onerror\=alert\(1\)\>")]
    [Arguments("`code` **bold** _it_ ~~no~~", @"\`code\` \*\*bold\*\* \_it\_ \~\~no\~\~")]
    [Arguments("&lt; $(alert)", @"\&lt\; \$\(alert\)")]
    [Arguments("- One: first.\n- Two: second.", "\\- One\\: first\\.\n\n\\- Two\\: second\\.")]
    [Arguments("Ærø, 東京 and 😀", @"Ærø\, 東京 and 😀")]
    public async Task AHoverShowsTheTextAsItIs(string text, string escaped) =>
        await Assert.That(MarkdownText.Escape(text)).IsEqualTo(escaped);

    // Every punctuation mark has its backslash, so taking one away from each gives the text back.
    [Test]
    public async Task NoNaughtyStringIsMarkdown()
    {
        foreach (var text in TheNaughtyStrings.All)
        {
            var read = new StringBuilder();
            var escaped = MarkdownText.Escape(text).Replace("\n\n", "\n");
            for (var i = 0; i < escaped.Length; i++)
            {
                var ch = escaped[i];
                if (ch == '\\')
                {
                    ch = escaped[++i];
                }
                else
                {
                    await Assert.That(char.IsAscii(ch) && (char.IsPunctuation(ch) || char.IsSymbol(ch))).IsFalse();
                }

                read.Append(ch);
            }

            await Assert.That(read.ToString()).IsEqualTo(text.Replace("\n\n", "\n"));
        }
    }
}
