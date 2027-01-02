public class ClientRoundTripTests
{
    // ReSharper disable NotAccessedPositionalProperty.Local
    record EmployeeRow(string Name, Status Status, string? ManagerName);

    record OrderSummary(string Region, decimal Total, int Count);

    record OrderRow(string Region, uint Quantity, ulong Sku);

    record EmployeeLocation(string Name, string City, string Country);

    record EmployeeCard(string Name, DepartmentCard Department);

    record DepartmentCard(string Name);

    // ReSharper restore NotAccessedPositionalProperty.Local

    [Test]
    public Task ToScryRequestTranslatesWithoutExecuting()
    {
        using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Closure-captured values (wanted, prefix, take) force the translator's
        // Expression.Compile().DynamicInvoke() evaluation path — the same path the browser explorer
        // exercises in WebAssembly.
        var wanted = Status.FullTime;
        var prefix = "A";
        var take = 5;

        // begin-snippet: translateWithoutExecuting
        var request = client.Source<Employee>("Employee")
            .Where(_ => _.Active &&
                        _.Status == wanted &&
                        _.Name.StartsWith(prefix))
            .OrderBy(_ => _.Name)
            .Take(take)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToScryRequest();
        // end-snippet

        // The request as it is sent, indented for reading: the same members in the same order as the
        // compact bytes on the wire, which the wire-format docs show as their worked example.
        var json = System.Text.Json.Nodes.JsonNode.Parse(ScryJson.Serialize(request))!
            .ToJsonString(new() { WriteIndented = true });
        return Verify(json, "json");
    }

    [Test]
    public async Task ARequestIsRenderedBackAsTheLinqThatWritesIt()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        var prefix = "A";
        var request = client.Source<Employee>("Employee")
            .Where(_ => _.Active &&
                        _.Name.StartsWith(prefix))
            .OrderBy(_ => _.Name)
            .Take(5)
            .ToScryRequest();

        // begin-snippet: renderRequest
        // The LINQ that writes this request, as text. Nothing is contacted.
        var rendered = ScryQueryRenderer.TryRender(request, out var code);
        // end-snippet

        // The closure's value is in the request as a constant, so it is in the snippet as one.
        await Assert.That(rendered).IsTrue();
        await Assert.That(code).IsEqualTo(
            """
            Query.Employee
            .Where(_ => _.Active && _.Name.StartsWith("A"))
            .OrderBy(_ => _.Name)
            .Take(5)
            .ToListAsync()
            """);
    }

    [Test]
    public async Task WhereOrderBySelect()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        var prefix = "A";

        var rows = await client.Source<Employee>("Employee")
            .Where(_ => _.Status == Status.FullTime &&
                        _.Name.StartsWith(prefix))
            .OrderBy(_ => _.Name)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToListAsync();

        await Verify(rows)
            .Snapshot(
                """
                [
                  {
                    Name: Aaron,
                    ManagerName: Alice
                  },
                  {
                    Name: Alice
                  }
                ]
                """);
    }

    [Test]
    public async Task GroupByAggregate()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var rows = await client.Source<Order>("Order")
            .GroupBy(_ => _.Region)
            .Select(_ => new OrderSummary(_.Key, _.Sum(_ => _.Amount), _.Count()))
            .ToListAsync();

        await Verify(rows);
    }

    [Test]
    public async Task ClosureCapturedConstant()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        var wanted = Status.Contractor;

        var rows = await client.Source<Employee>("Employee")
            .Where(_ => _.Status == wanted)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToListAsync();

        await Verify(rows)
            .Snapshot(
                """
                [
                  {
                    Name: Carol,
                    Status: Contractor
                  }
                ]
                """);
    }

    [Test]
    public async Task UnsignedMemberFilters()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        // uint/ulong literals have no dedicated ClrTypeTag; they use the String tag and the server
        // reconciles them to the member's real type via Convert.ChangeType. This pins the round-trip
        // through EF/LocalDB, including a Sku above long.MaxValue that a numeric Int64 tag would break.
        var quantity = 7u;
        var sku = ulong.MaxValue;

        var rows = await client.Source<Order>("Order")
            .Where(_ => _.Quantity == quantity && _.Sku == sku)
            .Select(_ => new OrderRow(_.Region, _.Quantity, _.Sku))
            .ToListAsync();

        await Verify(rows)
            .Snapshot(
                """
                [
                  {
                    Region: North,
                    Quantity: 7,
                    Sku: 18446744073709551615
                  }
                ]
                """);
    }

    // ulong.MaxValue read as a long is negative, so (long)_.Sku < 0 names the row the seed holds — and
    // sent as Sku < 0, parsed as the member's own ulong, it was the one row the filter lost; projected,
    // it was a value the client's long could not read. A cast across the sign at one width is refused
    // as the narrowing it is, in a filter and in a projection alike.
    [Test]
    public async Task ASignChangingCastIsRefused()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var filtered = await Assert.ThrowsExactlyAsync<NotSupportedException>(
            async () => await client.Source<Order>("Order")
                .Where(_ => (long) _.Sku < 0)
                .Select(_ => new OrderRow(_.Region, _.Quantity, _.Sku))
                .ToListAsync());
        var projected = await Assert.ThrowsExactlyAsync<NotSupportedException>(
            async () => await client.Source<Order>("Order")
                .Select(_ => new {Sku = (long) _.Sku})
                .ToListAsync());

        using (Assert.Multiple())
        {
            await Assert.That(filtered!.Message).Contains("'(Int64)' narrows a 'UInt64'");
            await Assert.That(projected!.Message).Contains("'(Int64)' narrows a 'UInt64'");
        }
    }

    // A batched terminal's token cannot take the query back out of the batch, which is one request,
    // but it still ends the wait: a caller that stopped before the batch was sent is not left awaiting
    // a task nothing may ever complete.
    [Test]
    public async Task ABatchedTerminalObservesItsToken()
    {
        var client = new ScryClient(
            (_, _) => throw new NotSupportedException(),
            batchTransport: (_, _) => throw new NotSupportedException());
        var batch = client.Batch();
        using var stopping = new CancelSource();

        var waiting = client.Source<Order>("Order")
            .Select(_ => new OrderRow(_.Region, _.Quantity, _.Sku))
            .InBatch(batch)
            .ToListAsync(stopping.Token);
        await stopping.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        await Assert.That(batch.Count).IsEqualTo(1);
    }

    [Test]
    public async Task UnsignedMemberOrdering()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var rows = await client.Source<Order>("Order")
            .OrderByDescending(_ => _.Sku)
            .Select(_ => new OrderRow(_.Region, _.Quantity, _.Sku))
            .ToListAsync();

        await Verify(rows);
    }

    [Test]
    public async Task ByteArrayEqualityFilter()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        // A closure-captured byte[] exercises ConstantOf's base64 encoding of ClrTypeTag.Bytes.
        var avatar = new byte[]
        {
            0x01,
            0x02,
            0x03
        };

        var rows = await client.Source<Employee>("Employee")
            .Where(_ => _.Avatar == avatar)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToListAsync();

        await Verify(rows)
            .Snapshot(
                """
                [
                  {
                    Name: Alice
                  }
                ]
                """);
    }

    [Test]
    public async Task CountTerminal()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var count = await client.Source<Employee>("Employee")
            .Where(_ => _.Active)
            .CountAsync();

        await Assert.That(count).IsEqualTo(3);
    }

    [Test]
    public async Task AnyTerminal()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);
        var prefix = "Z";

        var any = await client.Source<Employee>("Employee")
            .Where(_ => _.Name.StartsWith(prefix))
            .AnyAsync();

        await Assert.That(any).IsFalse();
    }

    [Test]
    public async Task CollectionShapingTerminals()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var query = client.Source<Employee>("Employee")
            .OrderBy(_ => _.Name)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name));

        // Every terminal sends the same list request and reshapes the four seeded rows client-side.
        var array = await query.ToArrayAsync();
        var hashSet = await query.ToHashSetAsync();
        var byName = await query.ToDictionaryAsync(_ => _.Name);
        var namesByStatus = await query.ToDictionaryAsync(_ => _.Name, _ => _.Status);
        var byStatus = await query.ToLookupAsync(_ => _.Status);

        using (Assert.Multiple())
        {
            await Assert.That(array.Select(_ => _.Name)).IsEquivalentTo(["Aaron", "Alice", "Bob", "Carol"], CollectionOrdering.Matching);
            await Assert.That(hashSet).Count().IsEqualTo(4);
            await Assert.That(byName.Keys).IsEquivalentTo(["Aaron", "Alice", "Bob", "Carol"]);
            await Assert.That(namesByStatus["Alice"]).IsEqualTo(Status.FullTime);
            await Assert.That(byStatus[Status.FullTime].Select(_ => _.Name)).IsEquivalentTo(["Aaron", "Alice"]);
        }
    }

    [Test]
    public async Task PagingWithSkipReportsHasMore()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Ordered by Name the four seeded employees are Aaron, Alice, Bob, Carol. A page size of 2
        // yields the first two with HasMore, then Skip(2) advances to the last two with HasMore false.
        var first = await client.Source<Employee>("Employee")
            .OrderBy(_ => _.Name)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToPageAsync(2);

        var second = await client.Source<Employee>("Employee")
            .OrderBy(_ => _.Name)
            .Skip(2)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToPageAsync(2);

        using (Assert.Multiple())
        {
            await Assert.That(first.Items.Select(_ => _.Name)).IsEquivalentTo(["Aaron", "Alice"], CollectionOrdering.Matching);
            await Assert.That(first.HasMore).IsTrue();
            await Assert.That(second.Items.Select(_ => _.Name)).IsEquivalentTo(["Bob", "Carol"], CollectionOrdering.Matching);
            await Assert.That(second.HasMore).IsFalse();
            // The Skip page is offset paging, so it carries no cursor; the unskipped page is seek-safe.
            await Assert.That(second.Cursor).IsNull();
        }
    }

    [Test]
    public async Task KeysetPagingWithCursor()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Ordered by Name: Aaron, Alice, Bob, Carol. Page 2 resumes past page 1 via the returned cursor
        // (a keyset seek), not an offset.
        IQueryable<EmployeeRow> Ordered() =>
            client.Source<Employee>("Employee")
                .OrderBy(_ => _.Name)
                .Select(_ =>
                    new EmployeeRow(
                        _.Name,
                        _.Status,
                        _.Manager!.Name));

        var first = await Ordered().ToPageAsync(2);
        var second = await Ordered().ToPageAsync(2, first.Cursor);

        string[] firstPage = ["Aaron", "Alice"];
        string[] secondPage = ["Bob", "Carol"];
        using (Assert.Multiple())
        {
            await Assert.That(first.Items.Select(_ => _.Name)).IsEquivalentTo(firstPage, CollectionOrdering.Matching);
            await Assert.That(first.HasMore).IsTrue();
            await Assert.That(first.Cursor).IsNotNull();
            await Assert.That(second.Items.Select(_ => _.Name)).IsEquivalentTo(secondPage, CollectionOrdering.Matching);
            await Assert.That(second.HasMore).IsFalse();
            // Last page — nothing left to resume.
            await Assert.That(second.Cursor).IsNull();
        }
    }

    // Guid and bool define no relational operator, so the seek past a cursor cannot be written as a
    // plain comparison. Each is exercised on the database, since the answer is the provider's.
    [Test]
    public async Task KeysetPagingOverAGuidKey()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        IQueryable<TicketName> Ordered() =>
            client.Source<Ticket>("Ticket")
                .OrderBy(_ => _.Token)
                .Select(_ => new TicketName(_.Name));

        var first = await Ordered().ToPageAsync(1);
        var second = await Ordered().ToPageAsync(1, first.Cursor);

        // The policy hides the closed ticket, so the two open ones are the whole result.
        string[] open = ["Login bug", "Signup crash"];
        using (Assert.Multiple())
        {
            await Assert.That(first.Cursor).IsNotNull();
            await Assert.That(first.HasMore).IsTrue();
            await Assert.That(second.HasMore).IsFalse();
            await Assert.That(first.Items.Concat(second.Items).Select(_ => _.Name)).IsEquivalentTo(open);
        }
    }

    [Test]
    public async Task KeysetPagingOverABoolKey()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Ordered by Active alone; the primary key is appended as the tiebreaker, so every page seeks
        // past a bool and an int together.
        IQueryable<EmployeeRow> Ordered() =>
            client.Source<Employee>("Employee")
                .OrderBy(_ => _.Active)
                .Select(_ =>
                    new EmployeeRow(
                        _.Name,
                        _.Status,
                        _.Manager!.Name));

        var names = new List<string>();
        var page = await Ordered().ToPageAsync(2);
        names.AddRange(page.Items.Select(_ => _.Name));
        while (page.HasMore)
        {
            page = await Ordered().ToPageAsync(2, page.Cursor);
            names.AddRange(page.Items.Select(_ => _.Name));
        }

        string[] all = ["Aaron", "Alice", "Bob", "Carol"];
        await Assert.That(names).IsEquivalentTo(all);
    }

    [Test]
    public async Task PagingOverAByteArrayKeyIssuesNoCursor()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // No comparison can seek past a byte[], so the page is answered without a cursor rather than
        // with one the next page would fault on.
        var page = await client.Source<Employee>("Employee")
            .OrderBy(_ => _.Avatar)
            .Select(_ =>
                new EmployeeRow(
                    _.Name,
                    _.Status,
                    _.Manager!.Name))
            .ToPageAsync(2);

        using (Assert.Multiple())
        {
            await Assert.That(page.Items).Count().IsEqualTo(2);
            await Assert.That(page.HasMore).IsTrue();
            await Assert.That(page.Cursor).IsNull();
        }
    }

    record TicketName(string Name);

    [Test]
    public async Task KeysetPagingMultiKeyVisitsEveryRowOnce()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // A composite order (Status, then Name) exercises the multi-key lexicographic seek plus the
        // appended primary-key tiebreaker. Paging all the way through must visit every row exactly once.
        IQueryable<EmployeeRow> Ordered() =>
            client.Source<Employee>("Employee")
                .OrderBy(_ => _.Status)
                .ThenBy(_ => _.Name)
                .Select(_ =>
                    new EmployeeRow(
                        _.Name,
                        _.Status,
                        _.Manager!.Name));

        var names = new List<string>();
        var page = await Ordered().ToPageAsync(2);
        names.AddRange(page.Items.Select(_ => _.Name));
        while (page.HasMore)
        {
            page = await Ordered().ToPageAsync(2, page.Cursor);
            names.AddRange(page.Items.Select(_ => _.Name));
        }

        // Status order is FullTime, PartTime, Contractor; the two full-timers (by Name) come first.
        string[] all = ["Aaron", "Alice", "Bob", "Carol"];
        await Assert.That(names).IsEquivalentTo(all, CollectionOrdering.Matching);
    }

    // A later OrderBy replaces the one before it, so the cursor seeks over the later one alone. One
    // that kept both would seek past Carol by her Status as well, and find no row after her.
    [Test]
    public async Task KeysetPagingSeeksOverTheLastOrderByAlone()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        IQueryable<EmployeeRow> Ordered() =>
            client.Source<Employee>("Employee")
                .OrderBy(_ => _.Status)
                .OrderByDescending(_ => _.Name)
                .Select(_ =>
                    new EmployeeRow(
                        _.Name,
                        _.Status,
                        _.Manager!.Name));

        var names = new List<string>();
        var page = await Ordered().ToPageAsync(1);
        names.AddRange(page.Items.Select(_ => _.Name));
        while (page.HasMore)
        {
            await Assert.That(page.Cursor).IsNotNull();
            page = await Ordered().ToPageAsync(1, page.Cursor);
            names.AddRange(page.Items.Select(_ => _.Name));
        }

        string[] all = ["Carol", "Bob", "Alice", "Aaron"];
        await Assert.That(names).IsEquivalentTo(all, CollectionOrdering.Matching);
    }

    record MachineName(string Name);

    // An ordering written before a SelectMany ordered the fleets, not their machines. Fleet and Machine
    // both have a Name, so a cursor that kept the fleets' descending one would seek the machines back
    // past it and repeat them.
    [Test]
    public async Task KeysetPagingAfterSelectManySeeksOverTheElementsOrdering()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        IQueryable<MachineName> Ordered() =>
            client.Source<Fleet>("Fleet")
                .OrderByDescending(_ => _.Name)
                .SelectMany(_ => _.Machines)
                .OrderBy(_ => _.Name)
                .Select(_ => new MachineName(_.Name));

        var names = new List<string>();
        var page = await Ordered().ToPageAsync(2);
        names.AddRange(page.Items.Select(_ => _.Name));
        while (page.HasMore)
        {
            await Assert.That(page.Cursor).IsNotNull();
            page = await Ordered().ToPageAsync(2, page.Cursor);
            names.AddRange(page.Items.Select(_ => _.Name));
        }

        string[] all = ["Annex press", "Big press", "Depot press", "Drill", "Old press", "Small press"];
        await Assert.That(names).IsEquivalentTo(all, CollectionOrdering.Matching);
    }

    // ManagerId is null for whoever has no manager, so the ordering's nulls are stepped past in one
    // direction and into in the other.
    [Test]
    public async Task KeysetPagingOverANullableKeyGoesForwardAndBack()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        IQueryable<EmployeeRow> Ordered() =>
            client.Source<Employee>("Employee")
                .OrderBy(_ => _.ManagerId)
                .Select(_ => new EmployeeRow(_.Name, _.Status, _.Manager!.Name));

        var pages = new List<ScryPage<EmployeeRow>>
        {
            await Ordered().ToPageAsync(1)
        };
        while (pages[^1].Cursor is { } cursor)
        {
            pages.Add(await Ordered().ToPageAsync(1, cursor));
        }

        var managers = pages.SelectMany(_ => _.Items).Select(_ => _.ManagerName).ToList();
        using (Assert.Multiple())
        {
            await Assert.That(pages[0].Previous).IsNull();
            await Assert.That(pages[^1].HasMore).IsFalse();
            await Assert.That(managers).Contains((string?) null);
            await Assert.That(managers).Contains(_ => _ is not null);
        }

        var back = pages[^1];
        for (var i = pages.Count - 2; i >= 0; i--)
        {
            back = await Ordered().ToPageAsync(1, back.Previous);
            await Assert.That(back.Items).IsEquivalentTo(pages[i].Items, CollectionOrdering.Matching);
        }

        await Assert.That(back.Previous).IsNull();
    }

    [Test]
    public async Task ToAsyncEnumerableNeedsATransportThatStreams()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // This client is built over a single-response transport. Rather than quietly buffering the
        // whole result and calling it a stream, the terminal says so.
        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(async () =>
        {
            await foreach (var _ in client.Source<Employee>("Employee").ToAsyncEnumerable())
            {
                Assert.Fail("No row should arrive over a transport that cannot stream.");
            }
        });

        await Assert.That(exception!.Message).Contains("does not stream");
    }

    [Test]
    public async Task ComplexTypeTraversal()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Filter through and project scalar leaves of the JSON-mapped Address complex type. The server
        // rebinds Address.City/Country onto EF, which translates them into the JSON column.
        var rows = await client.Source<Employee>("Employee")
            .Where(_ => _.Address.Country == "UK")
            .OrderBy(_ => _.Name)
            .Select(_ => new EmployeeLocation(_.Name, _.Address.City, _.Address.Country))
            .ToListAsync();

        await Verify(rows);
    }

    [Test]
    public async Task NestedProjectionIntoNavigation()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // Projecting into the Department navigation produces a nested result object rather than a
        // flattened column — the client emits a NestedValue and the row shape is { Name, Department: { Name } }.
        var rows = await client.Source<Employee>("Employee")
            .Where(_ => _.Active)
            .OrderBy(_ => _.Name)
            .Select(_ => new EmployeeCard(_.Name, new(_.Department!.Name)))
            .ToListAsync();

        await Verify(rows);
    }

    [Test]
    public async Task UnsupportedProjectionThrows()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            client.Source<Employee>("Employee")
                .Select(_ => _.Name)
                .ToListAsync());
    }

    // A method outside the callable set that reads the row has nowhere to run. The refusal names it,
    // since the translator is the only reporter for a query the analyzer could not see into.
    [Test]
    public async Task ClientSideCallIsNamedInTheRefusal()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            client.Source<Employee>("Employee")
                .Where(_ => Munge(_.Name) == "x")
                .Select(_ => new
                {
                    _.Name
                })
                .ToListAsync());

        await Assert.That(exception!.Message).Contains("ClientRoundTripTests.Munge");
        await Assert.That(exception.Message).Contains("client-side");
    }

    static string Munge(string value) => value;

    // begin-snippet: inProcessClient
    static ScryClient ClientFor(TestContext context) =>
        new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));
    // end-snippet
}
