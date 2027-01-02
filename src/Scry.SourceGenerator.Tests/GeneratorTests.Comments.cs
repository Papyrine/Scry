using System.Xml;
using System.Xml.Linq;
using NaughtyStrings;

// The model's own comments, read from the documentation file the compiler writes beside its DLL.
public partial class GeneratorTests
{
    const string commented =
        """
        using System;
        using System.Collections.Generic;
        using Scry;

        namespace Commented
        {
            /// <summary>What every row has. Not opted in, so a client never hears of it.</summary>
            public abstract class Entity<TKey>
            {
                /// <summary>The key of the row, a <typeparamref name="TKey"/>.</summary>
                public TKey Id { get; set; } = default!;

                /// <summary>When the row was written, in UTC.</summary>
                public virtual DateTime Written { get; set; }

                /// <summary>What the row may be called by.</summary>
                public virtual string Title { get; set; } = "";
            }

            public interface IPriced
            {
                /// <summary>What it costs, before tax.</summary>
                decimal Price { get; }
            }

            /// <summary>
            /// Something for sale.
            /// <para>Priced by <see cref="Price"/>, in a <see cref="Category"/>, and never below <see cref="Cost"/>.</para>
            /// <list type="bullet">
            /// <item><term>Listed</term><description>Shown to everyone.</description></item>
            /// <item>Withdrawn: see <see cref="Status.Withdrawn"/>.</item>
            /// </list>
            /// </summary>
            /// <remarks>Stored in the legacy catalogue.</remarks>
            [Queryable]
            public class Product : Entity<int>, IPriced
            {
                /// <inheritdoc/>
                public decimal Price { get; set; }

                /// <summary>What it cost us. Hidden, and so is this.</summary>
                [QueryIgnore]
                public decimal Cost { get; set; }

                /// <summary>The <see cref="Status"/> it is in, or <see langword="null"/>; since <see cref="DateOnly.MinValue"/>.</summary>
                public Status? Status { get; set; }

                /// <summary>Where <see cref="Warehouse"/> keeps it, by <see cref="Warehouse.Shelf">shelf</see>.</summary>
                public string Location { get; set; } = "";

                /// <summary>What it is filed under.</summary>
                public Category? Category { get; set; }

                // Overridden with no comment of its own, so it has the one it overrides.
                public override string Title { get; set; } = "";

                /// <summary>Written by the <see cref="Written"/> of <see cref="Product"/>; see <see href="https://example.com/why">why</see> and <see href="https://example.com/how"/>.</summary>
                public override DateTime Written { get; set; }

                public int Undocumented { get; set; }

                /// <remarks>Only remarks, which are not carried.</remarks>
                public int Remarked { get; set; }

                /// <summary>   </summary>
                public int Blank { get; set; }

                /// <summary>How big it is.</summary>
                public Size Size { get; set; } = new();
            }

            /// <summary>Where things are kept. Not opted in.</summary>
            public class Warehouse
            {
                public string Shelf { get; set; } = "";
            }

            /// <summary>A heading products are filed under, by <see cref="Product.Title"/>.</summary>
            [Queryable(Name = "Categories")]
            public class Category
            {
                public int Id { get; set; }

                /// <summary>
                /// The heading,
                ///    as it is   printed.
                /// </summary>
                [Obsolete("Use the code.")]
                public string Name { get; set; } = "";
            }

            /// <inheritdoc/>
            [Queryable]
            public class Bundle : Product
            {
                /// <inheritdoc cref="Product.Location"/>
                public string Crate { get; set; } = "";

                /// <inheritdoc cref="Product.Cost"/>
                public int Saving { get; set; }
            }

            /// <summary>How big something is.</summary>
            [QueryableComplex]
            public class Size
            {
                /// <summary>In millimetres.</summary>
                public int Width { get; set; }
            }

            /// <summary>What is sold, by month.</summary>
            /// <param name="Month">The month, as a number.</param>
            [QueryableView]
            public record Sales(int Month)
            {
                /// <summary>How many.</summary>
                public int Count { get; set; }
            }

            /// <summary>The state a product is in.</summary>
            public enum Status
            {
                /// <summary>For sale.</summary>
                Listed,
                Held,

                /// <summary>No longer for sale: once <see cref="Listed"/>, for <see cref="Product"/>s.</summary>
                Withdrawn
            }

            /// <summary>Changes what a <see cref="Product"/> costs, as <see cref="Repriced"/> says.</summary>
            [Command(typeof(Product), Name = "Reprice", Result = typeof(Repriced))]
            public class RepriceProduct
            {
                /// <summary>The product's key.</summary>
                public int Id { get; set; }

                /// <summary>The new price. Checked against <see cref="Margin"/>.</summary>
                public decimal Price { get; set; }

                /// <summary>Filled in by the server.</summary>
                [CommandIgnore]
                public decimal Margin { get; set; }
            }

            /// <summary>What a product cost before <see cref="RepriceProduct"/>.</summary>
            public class Repriced
            {
                /// <summary>The price it had.</summary>
                public decimal Before { get; set; }
            }

            /// <summary>Seeing what is withdrawn.</summary>
            [Capability(typeof(Product))]
            public class SeeWithdrawn;

            public partial class Outer
            {
                /// <summary>Declared inside another type.</summary>
                [Queryable]
                public class Nested
                {
                    public int Id { get; set; }

                    /// <summary>The same as any other.</summary>
                    public string Name { get; set; } = "";
                }
            }
        }
        """;

    [Test]
    public Task Comments()
    {
        using var model = new CommentedModel(commented);
        return Verify(model.Run());
    }

    // Neither the name of anything a client cannot see, nor anything said of it. The words are ones the
    // visible comments above do not use.
    [Test]
    [Arguments("Entity")]
    [Arguments("TKey")]
    [Arguments("IPriced")]
    [Arguments("Cost")]
    [Arguments("cost us")]
    [Arguments("Warehouse")]
    [Arguments("Shelf")]
    [Arguments("Margin")]
    [Arguments("Filled in")]
    [Arguments("legacy")]
    [Arguments("Only remarks")]
    [Arguments("never hears")]
    [Arguments("RepriceProduct")]
    public async Task ACommentCarriesNothingOfWhatIsHidden(string text)
    {
        using var model = new CommentedModel(commented);

        foreach (var generated in model.Sources())
        {
            await Assert.That(generated).DoesNotContain(text);
        }
    }

    // A missing file is how every model was read before there were comments to read, so each of the
    // others is held to it.
    [Test]
    [Arguments("")]
    [Arguments("not xml")]
    [Arguments("<doc><members><member name=\"T:Commented.Product\"><summary>Half a")]
    [Arguments("<doc><members><member name=\"T:Commented.Product\"><summary>Whole.</summary></member>")]
    [Arguments("<!DOCTYPE doc [<!ENTITY all \"All of it.\">]><doc><members><member name=\"T:Commented.Product\"><summary>&all;</summary></member></members></doc>")]
    [Arguments("<doc/>")]
    [Arguments("<members><member name=\"T:Commented.Product\"><summary>Elsewhere.</summary></member></members>")]
    [Arguments("<doc><members><member><summary>Of nothing.</summary></member></members></doc>")]
    [Arguments("<doc><members><member name=\"T:Commented.Gone\"><summary>Gone.</summary></member></members></doc>")]
    public async Task AFileThatCannotBeReadIsNone(string documentation)
    {
        using var model = new CommentedModel(commented);
        model.Documentation = null;
        var expected = model.Sources();

        model.Documentation = documentation;

        await Assert.That(model.Problems()).IsEmpty();
        await Assert.That(model.Sources()).IsEquivalentTo(expected);
    }

    // Something else is holding the file, as an editor or a build writing it does.
    [Test]
    public async Task AFileThatCannotBeOpenedIsNone()
    {
        using var model = new CommentedModel(commented);
        var documentation = model.Documentation;
        model.Documentation = null;
        var expected = model.Sources();

        model.Documentation = documentation;
        await using var held = new FileStream(model.DocumentationPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        await Assert.That(model.Sources()).IsEquivalentTo(expected);
    }

    // Every line terminator C# knows, each of which would end the comment and have what follows compiled.
    [Test]
    [Arguments("\r")]
    [Arguments("\n")]
    [Arguments("\r\n")]
    [Arguments("\u000B")]
    [Arguments("\u000C")]
    [Arguments("\u0085")]
    [Arguments("\u2028")]
    [Arguments("\u2029")]
    public async Task ACommentCannotEndItsLine(string terminator)
    {
        using var model = new CommentedModel(commented);

        await AssertInert(model, $"Before{terminator}public class Injected {{ }}{terminator}After");
    }

    [Test]
    [Arguments("*/ public class Injected { } /*")]
    [Arguments("</summary> */ public class Injected { }")]
    [Arguments("<b>unclosed")]
    [Arguments("&amp; &#x85; &lt;script&gt; ]]> <![CDATA[")]
    [Arguments("{0} {{source}} $\"{1}\" \"\"\" \\u000a \\")]
    [Arguments("#endif")]
    [Arguments("\u202Eevil\u202C \u2066isolated\u2069 \uFEFF")]
    [Arguments("\uD83D\uDE00 emoji, and العربية")]
    public async Task ACommentIsOnlyText(string text)
    {
        using var model = new CommentedModel(commented);

        await AssertInert(model, text);
    }

    [Test]
    public async Task NoNaughtyStringIsAnythingButText()
    {
        using var model = new CommentedModel(commented);

        await AssertInert(model, [.. TheNaughtyStrings.All]);
    }

    // Written with the same tokens as with no comment at all, in comments that are well formed.
    static async Task AssertInert(CommentedModel model, params string[] texts)
    {
        model.Documentation = null;
        var expected = model.Sources().Select(Tokens);

        model.Documentation = Everywhere(texts.Select(Carried));
        var sources = model.Sources();

        await Assert.That(sources.Select(Tokens)).IsEquivalentTo(expected);
        foreach (var source in sources)
        {
            var tree = CSharpSyntaxTree.ParseText(source, new(documentationMode: DocumentationMode.Diagnose));
            await Assert.That(tree.GetDiagnostics()).IsEmpty();
        }
    }

    static string Tokens(string source) =>
        string.Join(
            ' ',
            CSharpSyntaxTree.ParseText(source)
                .GetRoot()
                .DescendantTokens()
                .Select(_ => _.Text));

    // The text less what XML has no way of carrying, and so what no documentation file can hold.
    static string Carried(string text)
    {
        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Utf16SequenceLength == 2 ||
                XmlConvert.IsXmlChar((char) rune.Value))
            {
                builder.Append(rune);
            }
        }

        return builder.ToString();
    }

    // The same texts on everything that can have a comment: the first beside the element, and each as a
    // paragraph.
    static string Everywhere(IEnumerable<string> texts) =>
        new XElement(
                "doc",
                new XElement(
                    "members",
                    new[]
                        {
                            "T:Commented.Product",
                            "P:Commented.Product.Price",
                            "T:Commented.Status",
                            "F:Commented.Status.Held",
                            "T:Commented.RepriceProduct",
                            "P:Commented.RepriceProduct.Price",
                            "T:Commented.Repriced",
                            "P:Commented.Repriced.Before",
                            "T:Commented.SeeWithdrawn"
                        }
                        .Select(_ =>
                            new XElement(
                                "member",
                                new XAttribute("name", _),
                                new XElement("summary", texts.First(), texts.Select(text => new XElement("para", text)))))))
            .ToString(SaveOptions.DisableFormatting);

    // The documentation file is read again whenever it changed, and nothing is generated again unless
    // what a client can see of it did.
    [Test]
    [Arguments("What it cost us.", "What it cost the company.", false)]
    [Arguments("What it is filed under.", "Its heading.", true)]
    public async Task OnlyAVisibleCommentGeneratesAgain(string before, string after, bool generates)
    {
        using var model = new CommentedModel(commented);
        var first = model.Driver().RunGenerators(model.Consumer);

        model.Documentation = model.Documentation!.Replace(before, after);
        var second = first
            .WithUpdatedAnalyzerConfigOptions(model.Options("another"))
            .RunGenerators(model.Consumer);

        var reasons = second.GetRunResult().Results.Single()
            .TrackedOutputSteps
            .SelectMany(_ => _.Value)
            .SelectMany(_ => _.Outputs)
            .Select(_ => _.Reason)
            .Distinct();
        await Assert.That(reasons).IsEquivalentTo([generates ? IncrementalStepRunReason.Modified : IncrementalStepRunReason.Cached]);
    }

    // A comment is no part of what a client was generated against, so the stamp is the same without one.
    [Test]
    public async Task ACommentDoesNotMoveTheStamp()
    {
        using var model = new CommentedModel(commented);
        var with = Stamp(model.Sources());

        model.Documentation = null;

        await Assert.That(Stamp(model.Sources())).IsEqualTo(with);
    }

    static string Stamp(IEnumerable<string> sources) =>
        sources
            .SelectMany(_ => _.Split('\n'))
            .Single(_ => _.Contains("const string SchemaStamp"));

    /// <summary>A model compiled to a folder of its own, with its documentation file beside it.</summary>
    sealed class CommentedModel :
        IDisposable
    {
        TempDirectory directory = new();

        public CommentedModel(string source)
        {
            var references = ReferenceAssemblies();
            var model = CSharpCompilation.Create(
                "Commented.Model",
                [CSharpSyntaxTree.ParseText(source, new(documentationMode: DocumentationMode.Parse))],
                references,
                new(OutputKind.DynamicallyLinkedLibrary));
            using (var image = File.Create(DllPath))
            using (var documentation = File.Create(DocumentationPath))
            {
                var emit = model.Emit(image, xmlDocumentationStream: documentation);
                if (!emit.Success)
                {
                    throw new(string.Join('\n', emit.Diagnostics));
                }
            }

            Consumer = CSharpCompilation.Create(
                "Consumer",
                [CSharpSyntaxTree.ParseText("// consumer")],
                references,
                new(OutputKind.DynamicallyLinkedLibrary));
        }

        public string DocumentationPath => Path.Combine(directory, "Commented.Model.xml");

        string DllPath => Path.Combine(directory, "Commented.Model.dll");

        public CSharpCompilation Consumer { get; }

        public string? Documentation
        {
            get => File.Exists(DocumentationPath) ? File.ReadAllText(DocumentationPath) : null;
            set
            {
                if (value is null)
                {
                    File.Delete(DocumentationPath);
                }
                else
                {
                    File.WriteAllText(DocumentationPath, value);
                }
            }
        }

        public TestOptionsProvider Options(string stamp) =>
            new(
                new()
                {
                    ["build_property.ScryModelDll"] = DllPath,
                    ["build_property.ScryModelStamp"] = stamp
                });

        public GeneratorDriver Driver() =>
            CSharpGeneratorDriver.Create(
                generators: [new ScryGenerator().AsSourceGenerator()],
                optionsProvider: Options("first"),
                driverOptions: new(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        public GeneratorDriver Run() => Driver().RunGenerators(Consumer);

        public List<string> Problems() =>
            Run()
                .GetRunResult()
                .Diagnostics
                .Select(_ => _.ToString())
                .ToList();

        public List<string> Sources() =>
            Run()
                .GetRunResult()
                .Results
                .SelectMany(_ => _.GeneratedSources)
                .Select(_ => _.SourceText.ToString())
                .ToList();

        public void Dispose() => directory.Dispose();
    }
}
