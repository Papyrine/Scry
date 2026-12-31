/// <summary>
/// Side pipelines: a join's inner side and a set operand may carry filters and an ordering bounded by
/// Skip/Take. The wire carries them as <c>InnerOps</c> / <c>OperandOps</c>.
/// </summary>
public class SidePipelineTests
{
    // The inner side is the two highest-amount orders anywhere; joining on Region then pairs each
    // outer row only with inner rows that survived the bound.
    [Test]
    public async Task JoinsAgainstABoundedInnerSide()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var rows = await client.Source<Order>("Order")
            .Join(
                client.Source<Order>("Order").OrderByDescending(_ => _.Amount).Take(2),
                _ => _.Region,
                _ => _.Region,
                (outer, inner) => new {outer.Code, Matched = inner.Amount})
            .ToListAsync();

        using (Assert.Multiple())
        {
            // Top two by amount are 250 and 100, both North — so each North outer pairs with both,
            // and the South outer pairs with nothing.
            await Assert.That(rows).Count().IsEqualTo(4);
            await Assert.That(rows.Where(_ => _.Code == "40").Select(_ => _.Matched).Order()).IsEquivalentTo([100m, 250m], CollectionOrdering.Matching);
            await Assert.That(rows.Where(_ => _.Code == "8").Select(_ => _.Matched).Order()).IsEquivalentTo([100m, 250m], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task AnInnerSideFiltersBeforeItBounds()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        // A-grades are 100 (North) and 75 (South); the bound keeps the dearest one.
        var rows = await client.Source<Order>("Order")
            .Join(
                client.Source<Order>("Order").Where(_ => _.Grade == 'A').OrderByDescending(_ => _.Amount).Take(1),
                _ => _.Region,
                _ => _.Region,
                (outer, inner) => new {outer.Code, Matched = inner.Amount})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows).Count().IsEqualTo(2);
            await Assert.That(rows.Select(_ => _.Matched)).All(_ => Equals(_, 100m));
        }
    }

    // North rows, unioned with the single cheapest order anywhere.
    [Test]
    public async Task UnionsWithABoundedOperand()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var rows = await client.Source<Order>("Order")
            .Where(_ => _.Region == "North")
            .Select(_ => new {_.Code, _.Amount})
            .Union(
                client.Source<Order>("Order")
                    .OrderBy(_ => _.Amount)
                    .Take(1)
                    .Select(_ => new {_.Code, _.Amount}))
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.Code).Order()).IsEquivalentTo(["17", "40", "8"], CollectionOrdering.Matching);
    }

    // Skip slices from an ordered operand: the middle order by amount is the North "40", which Concat
    // then repeats rather than deduplicates.
    [Test]
    public async Task ConcatsASlicedOperand()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var rows = await client.Source<Order>("Order")
            .Where(_ => _.Region == "North")
            .Select(_ => new {_.Code})
            .Concat(
                client.Source<Order>("Order")
                    .OrderBy(_ => _.Amount)
                    .Skip(1)
                    .Take(1)
                    .Select(_ => new {_.Code}))
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.Code).Order()).IsEquivalentTo(["40", "40", "8"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnUnboundedOrderingIsRefusedAtTranslation()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            client.Source<Order>("Order")
                .Join(
                    client.Source<Order>("Order").OrderBy(_ => _.Amount),
                    _ => _.Region,
                    _ => _.Region,
                    (outer, inner) => new {outer.Code})
                .ToListAsync());

        await Assert.That(exception!.Message).Contains("bounded by Skip or Take");
    }

    [Test]
    public async Task UnorderedPagingIsRefusedAtTranslation()
    {
        await using var context = TestContext.CreateSeeded();
        var client = ClientFor(context);

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            client.Source<Order>("Order")
                .Join(
                    client.Source<Order>("Order").Take(1),
                    _ => _.Region,
                    _ => _.Region,
                    (outer, inner) => new {outer.Code})
                .ToListAsync());

        await Assert.That(exception!.Message).Contains("in that order");
    }

    // The same grammar server-side, for a request that did not come through the translator.
    [Test]
    public async Task TheServerRefusesAnUnboundedOrdering()
    {
        await using var context = TestContext.CreateSeeded();

        var request = QueryRequest.Create(
            "Order",
            [
                new JoinOp(
                    "Order",
                    JoinKind.Inner,
                    new MemberNode(["Region"]),
                    new MemberNode(["Region"]),
                    [new("Code", JoinSide.Outer, ["Code"])])
                {
                    InnerOps = [new OrderByOp(new MemberNode(["Amount"]), Descending: false)]
                }
            ]);

        var exception = Assert.ThrowsExactly<ScryValidationException>(
            () => SharedProcessor.Instance.Execute(request, context));

        await Assert.That(exception.Message).Contains("bounded by Skip or Take");
    }

    [Test]
    public async Task AGroupByCannotCrossToTheSide()
    {
        await using var context = TestContext.CreateSeeded();

        var request = QueryRequest.Create(
            "Order",
            [
                new JoinOp(
                    "Order",
                    JoinKind.Inner,
                    new MemberNode(["Region"]),
                    new MemberNode(["Region"]),
                    [new("Code", JoinSide.Outer, ["Code"])])
                {
                    InnerOps = [new GroupByOp([new MemberNode(["Region"])])]
                }
            ]);

        var exception = Assert.ThrowsExactly<ScryValidationException>(
            () => SharedProcessor.Instance.Execute(request, context));

        await Assert.That(exception.Message).Contains("is not allowed on a join's inner side");
    }

    static ScryClient ClientFor(TestContext context) =>
        new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));
}
