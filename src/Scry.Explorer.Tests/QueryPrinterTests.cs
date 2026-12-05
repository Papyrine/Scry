// The house style: the chain down the page, the projection down the page after it, and a predicate
// left on the one line it reads as.
public class QueryPrinterTests
{
    [Test]
    public Task BreaksTheChainAtEachOperator() =>
        Verify(QueryPrinter.Format("Query.Employee.Where(_ => _.Active).OrderBy(_ => _.Name).ToListAsync()"))
            .Snapshot(
                """
                Query.Employee
                    .Where(_ => _.Active)
                    .OrderBy(_ => _.Name)
                    .ToListAsync()
                """);

    // The builder writes its queries awaited, and an awaited chain is still a chain.
    [Test]
    public Task BreaksAnAwaitedChainTheSameWay() =>
        Verify(QueryPrinter.Format("await Query.Employee.Where(_ => _.Active).ToListAsync()"))
            .Snapshot(
                """
                await Query.Employee
                    .Where(_ => _.Active)
                    .ToListAsync()
                """);

    // Joined onto one line, a line comment would swallow what follows it and a string written over
    // several lines would be rewritten: such a query is left as written, and said to be.
    [Test]
    [Arguments("Query.Employee\n    // the active ones\n    .Where(_ => _.Active\n        // and named\n        && _.Name != null)")]
    [Arguments("Query.Employee.Where(_ => _.Name == @\"two\nlines\")")]
    [Arguments("Query.Employee.Where(_ => _.Name == \"\"\"\n    raw\n    \"\"\")")]
    public async Task LeavesWhatItWouldChangeAsWritten(string snippet)
    {
        var formatted = QueryPrinter.TryFormat(snippet, out var result, out var error);

        using (Assert.Multiple())
        {
            await Assert.That(formatted).IsFalse();
            await Assert.That(result).IsEqualTo(snippet);
            await Assert.That(error).Contains("left as written");
        }
    }

    // A block comment survives being put on one line, so it does not stop the query being formatted.
    [Test]
    public async Task FormatsAroundABlockComment() =>
        await Assert.That(QueryPrinter.TryFormat("Query.Employee.Where(_ => /* active */ _.Active)", out _, out _)).IsTrue();

    [Test]
    public Task BreaksAFlatProjectionOntoOneLinePerMember() =>
        Verify(QueryPrinter.Format("Query.Employee.Select(_ => new { _.Active, _.Id, _.Name })"))
            .Snapshot(
                """
                Query.Employee
                    .Select(_ =>
                        new
                        {
                            _.Active,
                            _.Id,
                            _.Name
                        })
                """);

    [Test]
    public Task BreaksANestedProjectionTheSameWay() =>
        Verify(QueryPrinter.Format("Query.Employee.Select(_ => new { _.Id, _.Name, Department = new { _.Department!.Name } })"))
            .Snapshot(
                """
                Query.Employee
                    .Select(_ =>
                        new
                        {
                            _.Id,
                            _.Name,
                            Department =
                                new
                                {
                                    _.Department!.Name
                                }
                        })
                """);

    [Test]
    public Task BreaksTwoNestedProjectionsSideBySide() =>
        Verify(QueryPrinter.Format("Query.Employee.Select(_ => new { _.Id, Department = new { _.Department!.Name }, Manager = new { _.Manager!.Name } })"))
            .Snapshot(
                """
                Query.Employee
                    .Select(_ =>
                        new
                        {
                            _.Id,
                            Department =
                                new
                                {
                                    _.Department!.Name
                                },
                            Manager =
                                new
                                {
                                    _.Manager!.Name
                                }
                        })
                """);

    // A predicate is one thought; stacking it would not make it a clearer one.
    [Test]
    public Task LeavesAPredicateOnOneLine() =>
        Verify(QueryPrinter.Format("Query.Employee.Where(_ => _.Active && _.Name.StartsWith(\"A\")).ToListAsync()"))
            .Snapshot(
                """
                Query.Employee
                    .Where(_ => _.Active && _.Name.StartsWith("A"))
                    .ToListAsync()
                """);

    // Only a projection breaks: a Select onto a single member is not a set of columns.
    [Test]
    public Task LeavesAScalarSelectOnOneLine() =>
        Verify(QueryPrinter.Format("Query.Employee.Select(_ => _.Name)"))
            .Snapshot(
                """
                Query.Employee
                    .Select(_ => _.Name)
                """);

    [Test]
    public async Task LeavesASourceWithNoOperatorsAlone() =>
        await Assert.That(QueryPrinter.Format("Query.Employee")).IsEqualTo("Query.Employee");

    [Test]
    public Task KeepsTheDeclarationsAheadOfTheQuery()
    {
        var formatted = QueryPrinter.Format(
            """
            var since = new DateOnly(2026, 1, 1);
            Query.Employee.Where(_ => _.Created >= since).ToListAsync()
            """);

        return Verify(formatted)
            .Snapshot(
                """
                var since = new DateOnly(2026, 1, 1);

                Query.Employee
                    .Where(_ => _.Created >= since)
                    .ToListAsync()
                """);
    }

    // Comments in the preamble are the caller's own; reformatting the query is no reason to lose them.
    [Test]
    public Task KeepsACommentInThePreamble()
    {
        var formatted = QueryPrinter.Format(
            """
            // Everyone hired this year.
            var since = new DateOnly(2026, 1, 1);


            Query.Employee.Where(_ => _.Created >= since)
            """);

        return Verify(formatted)
            .Snapshot(
                """
                // Everyone hired this year.
                var since = new DateOnly(2026, 1, 1);

                Query.Employee
                    .Where(_ => _.Created >= since)
                """);
    }

    [Test]
    public Task KeepsATrailingSemicolon() =>
        Verify(QueryPrinter.Format("Query.Employee.Select(_ => _.Name);"))
            .Snapshot(
                """
                Query.Employee
                    .Select(_ => _.Name);
                """);

    // Formatting formatted text changes nothing, so the button is safe to lean on.
    [Test]
    [Arguments("Query.Employee.Where(_ => _.Active).ToListAsync()")]
    [Arguments("Query.Employee.Select(_ => new { _.Id, Department = new { _.Department!.Name } })")]
    [Arguments("var since = new DateOnly(2026, 1, 1);\nQuery.Employee.Where(_ => _.Created >= since)")]
    public async Task IsIdempotent(string snippet)
    {
        var once = QueryPrinter.Format(snippet);

        await Assert.That(QueryPrinter.Format(once)).IsEqualTo(once);
    }

    [Test]
    public Task ReformatsAQueryAlreadySpreadOverLines()
    {
        var formatted = QueryPrinter.Format(
            """
            Query.Employee
                    .Select(_ => new
                        {
                    _.Id,
                          _.Name })
            """);

        return Verify(formatted)
            .Snapshot(
                """
                Query.Employee
                    .Select(_ =>
                        new
                        {
                            _.Id,
                            _.Name
                        })
                """);
    }

    [Test]
    public async Task ReportsAQueryThatDoesNotParse()
    {
        await Assert.That(QueryPrinter.TryFormat("Query.Employee.Where(_ => ", out _, out var error)).IsFalse();
        await Assert.That(error).Contains("does not parse");
    }

    // ParseExpression stops at the first token it cannot continue from, so trailing garbage would
    // otherwise parse "successfully" as its own prefix — and formatting would silently drop it.
    [Test]
    public async Task ReportsTrailingGarbageRatherThanDroppingIt()
    {
        await Assert.That(QueryPrinter.TryFormat("Query.Employee !! nonsense", out _, out var error)).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task ReportsAnEmptySnippet()
    {
        await Assert.That(QueryPrinter.TryFormat("   ", out _, out var error)).IsFalse();
        await Assert.That(error).Contains("no query");
    }

    // The preamble rule is the snippet layout's, and the format button reports it rather than
    // rewriting around it.
    [Test]
    public async Task ReportsAPreambleThatIsNotADeclaration()
    {
        await Assert.That(QueryPrinter.TryFormat("Console.WriteLine();\nQuery.Employee", out _, out var error)).IsFalse();
        await Assert.That(error).Contains("Only a variable declaration");
    }

    // Something left over after a complete query is a snippet that does not parse, and is reported as
    // that — not as a preamble that is not a declaration, which is what the parser makes of it.
    [Test]
    public async Task ReportsTrailingTextAfterAQueryAsNotParsing()
    {
        await Assert.That(QueryPrinter.TryFormat("Query.Employee.Where(_ => _.Active)) .CountAsync()", out _, out var error)).IsFalse();
        await Assert.That(error).IsNotNull().And.DoesNotContain("Only a variable declaration");
    }

    // Format leaves what it cannot read alone, for the callers that compose a query they know parses.
    [Test]
    public async Task FormatReturnsUnreadableTextUnchanged() =>
        await Assert.That(QueryPrinter.Format("Query.Employee.Where(_ => ")).IsEqualTo("Query.Employee.Where(_ => ");
}
