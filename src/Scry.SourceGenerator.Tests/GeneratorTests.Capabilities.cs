public partial class GeneratorTests
{
    const string capabilityModel = """
        using System;
        using Scry;

        namespace Sample.Model;

        [Queryable]
        public class Employee
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
        }

        [Capability(typeof(Employee), Policy = typeof(PromotePolicy))]
        public class Promote;

        [Capability(Name = "ViewPayroll")]
        [Obsolete("Read the payroll report instead.")]
        public class Payroll;

        // Server-only: the generator never reads a capability's policy.
        public class PromotePolicy;
        """;

    // No command: the facade is emitted for the capabilities alone, with no method, and the target's
    // model gains the two members a targeted command would add.
    [Test]
    public Task Capabilities() =>
        VerifyGenerated(capabilityModel);

    [Test]
    public async Task ACapabilityMovesTheSchemaStamp()
    {
        const string bare = """
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
            }
            """;

        await Assert.That(await Stamp(bare + "\n[Capability] public class Audit;")).IsNotEqualTo(await Stamp(bare));
    }

    [Test]
    [Arguments(
        "SCRY020",
        """
        [QueryableView] public class Totals { public int Count { get; set; } }
        [Capability(typeof(Totals))] public class Peek;
        """,
        "'Peek' is a capability decided for 'Totals', which is not a [Queryable] entity.")]
    [Arguments(
        "SCRY021",
        "[Capability(Name = \"lock\")] public class Peek;",
        "The capability name 'lock' on 'Peek' cannot be written as a C# member name")]
    [Arguments(
        "SCRY011",
        "[Command] public class Peek { } [Capability(Name = \"Peek\")] public class Look;",
        "The capability 'Look' and the command 'Peek' are both named 'Peek'.")]
    [Arguments(
        "SCRY011",
        "[Capability] public class Peek; [Capability(Name = \"Peek\")] public class Look;",
        "Two capabilities are named 'Peek'")]
    [Arguments(
        "SCRY016",
        """
        [Queryable] public class Badge { public int Id { get; set; } public bool CanPeek { get; set; } }
        [Capability(typeof(Badge))] public class Peek;
        """,
        "'Peek' would add 'CanPeek' to 'Badge', which already has a member of that name. Rename the member, or give the capability a different Name.")]
    [Arguments(
        "SCRY008",
        "[Command, Capability] public class Both { }",
        "'Both' carries [Command] and [Capability].")]
    public async Task AMisdeclaredCapabilityIsReported(string id, string declarations, string message)
    {
        var model = $$"""
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Employee
            {
                public int Id { get; set; }
            }

            {{declarations}}
            """;

        var result = (await RunGenerator(model)).GetRunResult();

        var diagnostic = result.Diagnostics.FirstOrDefault(_ => _.Id == id);
        await Assert.That(diagnostic).IsNotNull().Because(string.Join('\n', result.Diagnostics));
        using (Assert.Multiple())
        {
            await Assert.That(diagnostic!.GetMessage()).StartsWith(message);
            await Assert.That(result.Results.SelectMany(_ => _.GeneratedSources)).IsEmpty();
        }
    }
}
