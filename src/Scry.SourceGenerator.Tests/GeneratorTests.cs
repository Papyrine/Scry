public partial class GeneratorTests
{
    [Test]
    public Task EntitiesViewPocoAndEnum()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            public enum Status { FullTime, PartTime, Contractor }

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                public Status Status { get; set; }
                public bool Active { get; set; }
                public int? ManagerId { get; set; }
                public Employee? Manager { get; set; }
                public byte[] Avatar { get; set; } = [];
                [QueryIgnore] public decimal Salary { get; set; }
            }

            [QueryableView]
            public class EmployeeSummary
            {
                public string Department { get; set; } = "";
                public int Headcount { get; set; }
            }

            [QueryablePoco]
            public class Holiday
            {
                public string Name { get; set; } = "";
                public System.DateOnly Date { get; set; }
            }

            public class Secret
            {
                public string Token { get; set; } = "";
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task EnumValuesUnderlyingTypeAndFlags()
    {
        // Re-emitted with the values the model declares, its underlying type, and [Flags]: numbered by
        // position instead, Remote would be 3, and a combined flag — which travels by name — would
        // resolve to the wrong member on one side.
        const string model = """
            using System;
            using Scry;

            namespace Sample.Model;

            [Flags]
            public enum Perks : byte
            {
                None = 0,
                Parking = 1,
                Gym = 2,
                Remote = 4
            }

            public enum Priority
            {
                Low = 10,
                High = 20
            }

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public Perks Perks { get; set; }
                public Priority? Priority { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task UnannotatedBaseOverrideIndexerAndArrays()
    {
        // The unannotated base's members are the derived model's own; the override is emitted once
        // and carries the base declaration's attributes; the indexer is not a member; an array is a
        // collection of its element. Each is what the server reads by reflection.
        const string model = """
            using Scry;

            namespace Sample.Model;

            public abstract class Audited
            {
                public string CreatedBy { get; set; } = "";
                public virtual string Notes { get; set; } = "";
                [QueryIgnore] public virtual string Secret { get; set; } = "";
            }

            [Queryable]
            public class Invoice : Audited
            {
                public int Id { get; set; }
                public string Number { get; set; } = "";
                public override string Notes { get; set; } = "";
                public override string Secret { get; set; } = "";
                public string this[int index] => Number;
                [QueryableCollection] public string[] Tags { get; set; } = [];
                [QueryableCollection] public int[] Weights { get; set; } = [];
                public string[] Hidden { get; set; } = [];
            }
            """;

        return VerifyGenerated(model);
    }

    // Reflection on the server returns public instance properties alone, so a protected or a static
    // 'new' never reaches it and the base's public declaration is what it reads. The generator once let
    // the hiding declaration claim the name and then dropped it, hiding the base's member from the
    // client and from nothing else.
    [Test]
    public async Task ANewMemberTheServerCannotSeeLeavesTheBasesToTheModel()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            public class Base
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                public int Code { get; set; }
            }

            public class Mid : Base
            {
                protected new string Name { get; set; } = "";
                public static new int Code { get; set; }
            }

            [Queryable]
            public class Row : Mid
            {
                public bool Active { get; set; }
            }
            """;

        var row = (await GeneratedSources(model)).Single(_ => _.Contains("public class RowQueryModel"));

        using (Assert.Multiple())
        {
            await Assert.That(row).Contains("public string Name { get; init; } = null!;");
            await Assert.That(row).Contains("public int Code { get; init; }");
        }
    }

    // A 'new' member of another type is a different member under an inherited name, which the derived
    // model could carry only by hiding the inherited one — and the server reads the derived type. Refused
    // rather than emitted as the base's; the server refuses the same model at startup.
    [Test]
    public async Task AMemberHidingAnInheritedOneWithAnotherTypeIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Asset
            {
                public int Id { get; set; }
                public int Code { get; set; }
            }

            [Queryable]
            public class Vehicle : Asset
            {
                public new string Code { get; set; } = "";
            }
            """;

        var result = (await RunGenerator(model)).GetRunResult();

        var diagnostic = result.Diagnostics.Single();
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.Id).IsEqualTo("SCRY001");
            await Assert.That(diagnostic.GetMessage()).Contains("'Vehicle.Code' hides 'Asset.Code' with another type: 'string' where the hidden member is 'int'.");
            await Assert.That(result.Results.SelectMany(_ => _.GeneratedSources)).IsEmpty();
        }
    }

    // The underlying type is the declaration's, as Enum.GetUnderlyingType reads it on the server. Read
    // off the members' constants instead, an enum with none stamped as an int whatever it was declared over.
    [Test]
    public async Task AnEnumWithNoMembersKeepsItsUnderlyingType()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            public enum Empty : byte
            {
            }

            [Queryable]
            public class Row
            {
                public int Id { get; set; }
                public Empty Kind { get; set; }
            }
            """;

        var enums = (await GeneratedSources(model)).Single(_ => _.Contains("public enum Empty"));

        await Assert.That(enums).Contains("public enum Empty : byte");
    }

    [Test]
    public Task Hierarchy()
    {
        // Vehicle opts in and so inherits the base model, declaring only its own members. Artwork
        // derives from an opted-in type but never opted in itself, so it is not emitted at all —
        // opting in is a statement about the type it is written on, not about its subclasses.
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Asset
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }

            [Queryable]
            public class Vehicle : Asset
            {
                public int Wheels { get; set; }
            }

            public class Artwork : Asset
            {
                public string Medium { get; set; } = "";
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task CollectionNavigation()
    {
        // Lines opts in and is emitted as an aggregable list; Tags is a collection of a type that is
        // not opted in, and Notes is a collection that never asked to be exposed. Both stay invisible.
        // Codes, Scores and Grades are collections of values (EF primitive collections), whose element
        // is spelled exactly as a scalar member of the same type would be — including re-emitting the
        // enum, which is only reachable through the collection.
        const string model = """
            using System.Collections.Generic;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Order
            {
                public int Id { get; set; }
                public string Region { get; set; } = "";
                [QueryableCollection] public List<OrderLine> Lines { get; set; } = [];
                [QueryableCollection] public List<Tag> Tags { get; set; } = [];
                public List<OrderLine> Notes { get; set; } = [];
                [QueryableCollection] public List<string> Codes { get; set; } = [];
                [QueryableCollection] public List<int?> Scores { get; set; } = [];
                [QueryableCollection] public List<Grade> Grades { get; set; } = [];
                public List<string> Secrets { get; set; } = [];
            }

            public enum Grade
            {
                Low,
                High
            }

            [Queryable]
            public class OrderLine
            {
                public int Id { get; set; }
                public decimal Price { get; set; }
            }

            public class Tag
            {
                public string Name { get; set; } = "";
            }
            """;

        return VerifyGenerated(model);
    }

    // The shape a client projects a collection from — Select(_ => new Shape(_.Id, _.Title,
    // _.Divisions.Select(d => d.Title).ToList())) — needs nothing of the generated model beyond the
    // collection typed as a read-only list of the element's query model, which is what this pins.
    [Test]
    public Task ProjectableCollection()
    {
        const string model = """
            using System.Collections.Generic;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Brief
            {
                public int Id { get; set; }
                public string Title { get; set; } = "";
                [QueryableCollection] public List<Division> Divisions { get; set; } = [];
            }

            [Queryable]
            public class Division
            {
                public int Id { get; set; }
                public string Title { get; set; } = "";
                public int BriefId { get; set; }
                public Brief? Brief { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task NamedSources()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "Staff")]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }

            [QueryableView(Name = "Headcount")]
            public class EmployeeSummary
            {
                public int Total { get; set; }
            }

            [QueryablePoco(Name = "PublicHoliday")]
            public class Holiday
            {
                public string Name { get; set; } = "";
            }

            // A blank name is treated as unset, so this stays 'Order'.
            [Queryable(Name = "  ")]
            public class Order
            {
                public decimal Amount { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task ComplexType()
    {
        const string model = """
            using System.Collections.Generic;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                // A required and an optional complex member: both resolve to the complex query model.
                public Address Address { get; set; } = new();
                public Address? SecondaryAddress { get; set; }
                // A collection of the complex type — a JSON array. It opts in like any other
                // collection and is emitted as an aggregable list of the same query model, which is
                // what keeps the emission and the server's introspection (and so the stamp) identical.
                [QueryableCollection] public List<Address> PreviousAddresses { get; set; } = [];
            }

            // A complex value type: gets its own query model and is a navigation target, but no entry
            // point on ScryQuery. [QueryIgnore] still hides a member.
            [QueryableComplex]
            public class Address
            {
                public string City { get; set; } = "";
                public string Country { get; set; } = "";
                [QueryIgnore] public string Secret { get; set; } = "";
            }
            """;

        return VerifyGenerated(model);
    }

    [Test]
    public Task Obsolete()
    {
        // A deprecated source, a deprecated member, and a deprecation with no message. The message on
        // Code carries a quote and a backslash, which the emitted literal has to survive. Department is
        // deprecated as a type, so the navigation to it and its own entry point are uses of an obsolete
        // type inside generated code — what the header's pragma exists for.
        const string model = """
            using System;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }

                [Obsolete("Use Name instead: \"FullName\" was split in the C:\\Payroll migration.")]
                public string Code { get; set; } = "";

                public string Name { get; set; } = "";

                [Obsolete]
                public bool Active { get; set; }

                public Department? Department { get; set; }
            }

            [Queryable]
            [Obsolete("Flattened into Employee.Name.")]
            public class Department
            {
                public int Id { get; set; }
            }

            // Deprecated as an error on the server. The client is still only warned: the server
            // executes queries against it either way, and a build break would say otherwise.
            [Queryable]
            [Obsolete("Superseded by Employee.Active.", error: true)]
            public class Retired
            {
                public int Id { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // A deprecated model type is used by generated code the consumer cannot edit: every navigation to
    // it, and its own entry point. '<auto-generated/>' does not suppress CS0612/CS0618, so without the
    // header's pragma a consumer building with TreatWarningsAsErrors would fail on those uses. The
    // consumer's own query code is outside these files and still warns.
    [Test]
    public async Task GeneratedCodeDoesNotWarnOnItsOwnObsoleteTypes()
    {
        const string model = """
            using System;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public Department? Department { get; set; }
            }

            [Queryable]
            [Obsolete("Flattened into Employee.Name.")]
            public class Department
            {
                public int Id { get; set; }
            }
            """;

        var compilation = CSharpCompilation.Create(
            "Generated",
            (await GeneratedSources(model)).Select(_ => CSharpSyntaxTree.ParseText(_)),
            ReferenceAssemblies(),
            new(OutputKind.DynamicallyLinkedLibrary));

        // Only the obsolete diagnostics are asserted on: Scry.Client is deliberately not referenced
        // here, so the entry point's own unresolved names are expected and beside the point.
        var obsolete = compilation.GetDiagnostics()
            .Where(_ => _.Id is "CS0612" or "CS0618" or "CS0619")
            .ToList();

        await Assert.That(obsolete).IsEmpty().Because(string.Join('\n', obsolete));
    }

    // Deprecating something leaves the queryable surface exactly as it was, so the stamp must not move.
    // Were it hashed, marking one member [Obsolete] would report every deployed client as stale — the
    // opposite of what a deprecation window is for.
    [Test]
    public async Task ObsoleteDoesNotAffectTheSchemaStamp()
    {
        const string bare = """
            using System;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }
            """;

        const string annotated = """
            using System;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            [Obsolete("Going away.")]
            public class Employee
            {
                public int Id { get; set; }
                [Obsolete] public string Name { get; set; } = "";
            }
            """;

        await Assert.That(await Stamp(annotated)).IsEqualTo(await Stamp(bare));
    }

    // The counterpart to the test above, and the reason the two are worth stating together: [Sensitive]
    // changes what an already-deployed client may do, where [Obsolete] only changes what it is told. A
    // client generated before the marking keeps asking in URLs and starts being refused, so the stamp
    // has to move — that is what turns the refusal into a reported staleness with a fix attached.
    [Test]
    public async Task SensitiveMovesTheSchemaStamp()
    {
        const string bare = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Ssn { get; set; } = "";
            }
            """;

        const string marked = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                [Sensitive] public string Ssn { get; set; } = "";
            }
            """;

        const string wholeType = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            [Sensitive]
            public class Employee
            {
                public int Id { get; set; }
                public string Ssn { get; set; } = "";
            }
            """;

        using (Assert.Multiple())
        {
            await Assert.That(await Stamp(marked)).IsNotEqualTo(await Stamp(bare));
            await Assert.That(await Stamp(wholeType)).IsNotEqualTo(await Stamp(bare));

            // Marking the type is not the same statement as marking its one member, so the two do not
            // collapse onto each other: the type's mark reaches members added later, and any navigation
            // into it.
            await Assert.That(await Stamp(wholeType)).IsNotEqualTo(await Stamp(marked));
        }
    }

    [Test]
    public Task Sensitive()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                [Sensitive] public string Ssn { get; set; } = "";
                public Payroll? Payroll { get; set; }
            }

            [QueryableComplex]
            [Sensitive]
            public class Payroll
            {
                public decimal Salary { get; set; }
            }
            """;

        return Verify(RunGenerator(model));
    }

    // [Masked] and [Masked<TPolicy>] are two attribute types in metadata, the second reached through its
    // instantiation rather than by name, and either widens a value type to its nullable. Which policy
    // decides is the server's business.
    [Test]
    public async Task MaskedWidensAValueTypeEitherWay()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                [Masked] public int Grade { get; set; }
                [Masked<SalaryPolicy>] public decimal Salary { get; set; }
            }

            public sealed class SalaryPolicy;
            """;

        var generated = string.Join('\n', await GeneratedSources(model));
        using (Assert.Multiple())
        {
            await Assert.That(generated).Contains("public int? Grade { get; init; }");
            await Assert.That(generated).Contains("public decimal? Salary { get; init; }");
        }
    }

    // Every kind of member a mask can hide, each generated with room for what it reads as there: null,
    // however the model declares it, and for a collection no elements.
    [Test]
    public Task Masked()
    {
        const string model = """
            #nullable enable
            using System.Collections.Generic;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                [Masked] public int Grade { get; set; }
                [Masked] public string BankAccount { get; set; } = "";
                [Masked] public string? Nickname { get; set; }
                [Masked] public byte[] Photo { get; set; } = [];
                [Masked] public Employee Manager { get; set; } = null!;
                [Masked] [QueryableCollection] public List<Employee> Reports { get; set; } = [];
                [Masked] [QueryableCollection] public List<string> Allowances { get; set; } = [];
            }
            """;

        return Verify(RunGenerator(model));
    }

    // The null a masked string reads as is one it could already hold, so only the annotation the client
    // is generated with changes. In the stamp, it would report every deployed client as stale for a
    // surface that did not move. A value type's nullable is another type, and does move it.
    [Test]
    public async Task MaskingAReferenceDoesNotMoveTheStamp()
    {
        static string Model(string grade, string others) => $$"""
            #nullable enable
            using System.Collections.Generic;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                {{grade}} public int Grade { get; set; }
                {{others}} public string BankAccount { get; set; } = "";
                {{others}} public byte[] Photo { get; set; } = [];
                {{others}} public Employee Manager { get; set; } = null!;
                {{others}} [QueryableCollection] public List<Employee> Reports { get; set; } = [];
            }
            """;

        var bare = await Stamp(Model("", ""));
        using (Assert.Multiple())
        {
            await Assert.That(await Stamp(Model("", "[Masked]"))).IsEqualTo(bare);
            await Assert.That(await Stamp(Model("[Masked]", ""))).IsNotEqualTo(bare);
        }
    }

    static async Task<string> Stamp(string modelSource) =>
        (await GeneratedSources(modelSource))
            .SelectMany(_ => _.Split('\n'))
            .Single(_ => _.Contains("public const string SchemaStamp"));

    // The generator runs inside the compiler process, whose working directory is not the project's.
    // A relative path passes the targets' own checks, which evaluate it against the project, and
    // reached the generator as a file that does not exist — which generated nothing and said nothing.
    [Test]
    public Task ARelativeModelPathIsReported()
    {
        var consumer = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText("// consumer")],
            ReferenceAssemblies(),
            new(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new ScryGenerator().AsSourceGenerator()],
            additionalTexts: null,
            parseOptions: null,
            optionsProvider: new TestOptionsProvider(
                new()
                {
                    ["build_property.ScryModelDll"] = @"bin\Sample.Model.dll"
                }));

        return Verify(driver.RunGenerators(consumer));
    }

    // A member or an enum value can be named with a reserved keyword — with a verbatim prefix in C#,
    // and bare in a language that has no such reservation — and the metadata carries the bare name.
    // Emitted bare, the generated model did not compile.
    [Test]
    public Task KeywordMemberNamesAreEscaped()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            public enum Kind
            {
                @default = 0,
                @override = 1
            }

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string @event { get; set; } = "";
                public Kind @class { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // The generated enums share one namespace, so two of the model's with one name would be emitted
    // as one, carrying one's values under both. Reported against the model; the server refuses the
    // same model at startup.
    [Test]
    public async Task EnumsSharingANameAreReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model
            {
                [Queryable]
                public class Employee
                {
                    public int Id { get; set; }
                    public Hr.Status Employment { get; set; }
                    public Payroll.Status Pay { get; set; }
                }
            }

            namespace Hr
            {
                public enum Status { Active, Left }
            }

            namespace Payroll
            {
                public enum Status { Paid = 4, Held = 9 }
            }
            """;

        var diagnostic = (await RunGenerator(model)).GetRunResult().Diagnostics.Single();
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.Id).IsEqualTo("SCRY001");
            await Assert.That(diagnostic.GetMessage()).Contains("The enums 'Hr.Status' and 'Payroll.Status' are both reachable from the queryable surface and share the name 'Status'.");
        }
    }

    [Test]
    public Task DuplicateSourceNameIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "Staff")]
            public class Employee
            {
                public int Id { get; set; }
            }

            [Queryable(Name = "Staff")]
            public class Contractor
            {
                public int Id { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // The other axis of the same clash: a query model is named for its type, so two types of one simple
    // name are one class whatever each is named on the wire. Reported once, as the type-name clash, since
    // the fix a source-name clash names cannot work here — and reported the same whether the source
    // names happen to clash too.
    [Test]
    [Arguments("[Queryable(Name = \"Staff\")]", "[Queryable(Name = \"Payees\")]")]
    [Arguments("[Queryable]", "[Queryable]")]
    public async Task TypeNamesSharingAQueryModelAreReported(string first, string second)
    {
        var model = $$"""
            using Scry;

            namespace Hr
            {
                {{first}}
                public class Employee
                {
                    public int Id { get; set; }
                }
            }

            namespace Payroll
            {
                {{second}}
                public class Employee
                {
                    public int Id { get; set; }
                }
            }
            """;

        var result = (await RunGenerator(model)).GetRunResult();

        var diagnostic = result.Diagnostics.Single();
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.Id).IsEqualTo("SCRY002");
            await Assert.That(diagnostic.GetMessage()).IsEqualTo("Two queryable types named 'Employee' would both be generated as 'EmployeeQueryModel'. A query model is named for its type rather than its source, so [Queryable(Name = \"...\")] cannot tell them apart: rename one of the types.");
            await Assert.That(result.Results.SelectMany(_ => _.GeneratedSources)).IsEmpty();
        }
    }

    // An enum is emitted as a type of its own name, and a reserved keyword cannot be written as one.
    // Refused rather than escaped, as a source name is: every member typed as the enum spells its name
    // on both sides, and an '@' the server's description does not carry would move the stamp.
    [Test]
    public async Task KeywordEnumNameIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            public enum @lock
            {
                Open,
                Shut
            }

            [Queryable]
            public class Door
            {
                public int Id { get; set; }
                public @lock State { get; set; }
            }
            """;

        var result = (await RunGenerator(model)).GetRunResult();

        var diagnostic = result.Diagnostics.Single();
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.Id).IsEqualTo("SCRY019");
            await Assert.That(diagnostic.GetMessage()).IsEqualTo("The enum 'lock' is emitted as a type of its own name, which cannot be written as a C# type name, so nothing can be generated for it. Rename it to a plain identifier that is not a reserved keyword.");
            await Assert.That(result.Results.SelectMany(_ => _.GeneratedSources)).IsEmpty();
        }
    }

    // A source name is also the property the entry point exposes, so one that is not an identifier
    // would emit a ScryQuery that does not parse — in a file the consumer cannot edit. Reported
    // against the model instead, naming the attribute to fix. The server refuses the same name at
    // startup, so which side is built first does not change where the mistake surfaces.
    [Test]
    public Task InvalidSourceNameIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "Sales Region")]
            public class SalesRegion
            {
                public int Id { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // A reserved keyword is a valid wire name but needs an '@' to be a member name, and the wire name
    // carries none — so it is refused rather than silently escaped into something the client would
    // then have to spell differently from the name on the wire.
    [Test]
    public Task KeywordSourceNameIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "class")]
            public class Classroom
            {
                public int Id { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // A source named for a member ScryQuery declares itself would emit a ScryQuery that does not compile.
    [Test]
    public Task SourceNameTakenByScryQueryIsReported()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "SchemaStamp")]
            public class Stamp
            {
                public int Id { get; set; }
            }
            """;

        return VerifyGenerated(model);
    }

    // A source name that is a contextual keyword needs no escaping, so it is emitted as written.
    [Test]
    public async Task ContextualKeywordSourceNameIsEmitted()
    {
        const string model = """
            using Scry;

            namespace Sample.Model;

            [Queryable(Name = "record")]
            public class Recording
            {
                public int Id { get; set; }
            }
            """;

        await Assert.That((await GeneratedSources(model)).Any(_ => _.Contains("IQueryable<RecordingQueryModel> record =>"))).IsTrue();
    }

    // The generator must ignore [PreviousNames] outright. A previous name is a server-side
    // compatibility affordance; emitting one — or letting it reach the schema stamp — would put a name
    // into the client that the current surface does not have, and would stop a rename registering as
    // drift. Identical output for the annotated and unannotated model is the check.
    [Test]
    public async Task PreviousNamesDoNotAffectGeneratedOutput()
    {
        const string bare = """
            using Scry;

            namespace Sample.Model;

            public enum Status { FullTime, Contractor }

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
                public Status Status { get; set; }
            }

            [Command(typeof(Employee))]
            public class Promote
            {
                public int Id { get; set; }
            }

            [Capability(typeof(Employee))]
            public class Review;
            """;

        const string annotated = """
            using Scry;

            namespace Sample.Model;

            public enum Status { FullTime, [PreviousNames("Freelancer")] Contractor }

            [Queryable]
            [PreviousNames("Staff")]
            public class Employee
            {
                public int Id { get; set; }
                [PreviousNames("FullName")] public string Name { get; set; } = "";
                public Status Status { get; set; }
            }

            [Command(typeof(Employee))]
            [PreviousNames("Advance")]
            public class Promote
            {
                public int Id { get; set; }
            }

            [Capability(typeof(Employee))]
            [PreviousNames("Appraise")]
            public class Review;
            """;

        await Assert.That(await GeneratedSources(annotated)).IsEquivalentTo(await GeneratedSources(bare), CollectionOrdering.Matching);
    }

    // Refused rather than classified as whichever attribute the reader met last: the server reads
    // them in an order of its own, and the two would disagree about what the type is.
    [Test]
    public async Task ATypeOptedInTwiceIsRefused()
    {
        const string model =
            """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            [QueryableComplex]
            public class Both
            {
                public int Id { get; set; }
            }

            [Queryable]
            public class Fine
            {
                public int Id { get; set; }
            }
            """;

        var result = (await RunGenerator(model)).GetRunResult();

        var diagnostic = result.Diagnostics.Single(_ => _.Id == "SCRY008");
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.GetMessage()).StartsWith("'Both' carries [Queryable] and [QueryableComplex].");
            await Assert.That(result.Results.SelectMany(_ => _.GeneratedSources)).IsEmpty();
        }
    }

    static async Task<List<string>> GeneratedSources(string modelSource) =>
        (await RunGenerator(modelSource))
            .GetRunResult()
            .Results
            .SelectMany(_ => _.GeneratedSources)
            .Select(_ => _.SourceText.ToString())
            .ToList();

    static async Task VerifyGenerated(string modelSource) =>
        await Verify(await RunGenerator(modelSource));

    static async Task<GeneratorDriver> RunGenerator(string modelSource)
    {
        var references = ReferenceAssemblies();
        var modelCompilation = CSharpCompilation.Create(
            "Sample.Model",
            [CSharpSyntaxTree.ParseText(modelSource)],
            references,
            new(OutputKind.DynamicallyLinkedLibrary));

        var dllPath = new TempFile("dll");
        var emit = modelCompilation.Emit(dllPath);
        await Assert.That(emit.Success).IsTrue().Because(string.Join('\n', emit.Diagnostics));

        var consumer = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText("// consumer")],
            references,
            new(OutputKind.DynamicallyLinkedLibrary));

        var generator = new ScryGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            additionalTexts: null,
            parseOptions: null,
            optionsProvider: new TestOptionsProvider(
                new()
                {
                    ["build_property.ScryModelDll"] = dllPath
                }));

        return driver.RunGenerators(consumer);
    }

    static List<MetadataReference> ReferenceAssemblies()
    {
        var trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = trusted
            .Split(Path.PathSeparator)
            .Where(_ => _.Length > 0)
            .Select(MetadataReference (_) => MetadataReference.CreateFromFile(_))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(QueryableAttribute).Assembly.Location));
        return references;
    }
}