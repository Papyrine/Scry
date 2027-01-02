using DbContext = Microsoft.EntityFrameworkCore.DbContext;
using CarrierModel = NestingModel.CarrierModel;
using CrateModel = NestingModel.CrateModel;
using DepotModel = NestingModel.DepotModel;

/// <summary>
/// An object built inside an object, to any depth the server allows, and inside an element of a
/// projected collection: each reads a navigation of the one it is in, and is held to the policy, the
/// mask and the limits that reading the same members flat would be.
/// </summary>
public class NestedObjectTests
{
    // ReSharper disable NotAccessedPositionalProperty.Local
    record CrateCard(string Code, CarrierCard Carrier);

    record CarrierCard(string? Name, CountryCard Country);

    record CountryCard(string? Name);

    // ReSharper restore NotAccessedPositionalProperty.Local

    static NestingModel model = null!;

    [Before(Class)]
    public static async Task Start() =>
        model = await NestingModel.Start("NestedObject");

    [After(Class)]
    public static async Task Stop() =>
        await model.DisposeAsync();

    [Test]
    public async Task AnObjectInsideAnObject()
    {
        await using var context = model.Open();

        var rows = await Crates(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new CrateCard(_.Code, new(_.Carrier!.Name, new(_.Carrier.Country!.Name))))
            .ToListAsync();

        await Verify(rows);
    }

    // The object's own path is the navigation it reads beyond the one it is in, so each is written once.
    [Test]
    public async Task TheWireCarriesEachObjectFromTheOneItIsIn()
    {
        await using var context = model.Open();

        var request = Crates(context)
            .Select(_ => new CrateCard(_.Code, new(_.Carrier!.Name, new(_.Carrier.Country!.Name))))
            .ToScryRequest();

        await Assert.That(Projection(request)).IsEqualTo(
            """
            ["Code",{"name":"Carrier","value":{"$type":"nested","path":"Carrier","projection":{"members":["Name",{"name":"Country","value":{"$type":"nested","path":"Country","projection":{"members":["Name"]}}}]}}}]
            """);
    }

    // An object holding nothing but another has no member of its own to say what it reads, and takes
    // the navigation the other steps off.
    [Test]
    public async Task AnObjectOfNothingButAnother()
    {
        await using var context = model.Open();
        var query = Crates(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                Carrier = new
                {
                    Country = new {_.Carrier!.Country!.Name}
                }
            });

        using (Assert.Multiple())
        {
            await Assert.That(Projection(query.ToScryRequest())).IsEqualTo(
                """
                [{"name":"Carrier","value":{"$type":"nested","path":"Carrier","projection":{"members":[{"name":"Country","value":{"$type":"nested","path":"Country","projection":{"members":["Name"]}}}]}}}]
                """);
            await Assert.That((await query.ToListAsync()).Select(_ => _.Carrier.Country.Name)).IsEquivalentTo(["Norway", null, null], CollectionOrdering.Matching);
        }
    }

    // An initializer and a constructor read the same way at every level, and a leaf is any expression.
    [Test]
    public async Task InitializersAndComputedLeavesNestToo()
    {
        await using var context = model.Open();

        var rows = await Crates(context)
            .Where(_ => _.Id == 1)
            .Select(_ => new CrateModel
            {
                Code = _.Code.ToLower(),
                Carrier = new CarrierModel
                {
                    Name = _.Carrier!.Name!.ToUpper(),
                    Country = new()
                    {
                        Name = _.Carrier.Country!.Name + ", by sea"
                    }
                }
            })
            .ToListAsync();

        var crate = rows.Single();
        await Assert.That((crate.Code, crate.Carrier!.Name, crate.Carrier.Country!.Name)).IsEqualTo(("c1", "SWIFT", "Norway, by sea"));
    }

    [Test]
    public async Task AnObjectInsideAnElement()
    {
        await using var context = model.Open();

        var rows = await Depots(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Name,
                Crates = _.Crates
                    .Where(c => c.Size.Height < 50)
                    .Select(c => new
                    {
                        c.Code,
                        Carrier = new
                        {
                            c.Carrier!.Name,
                            Country = new {c.Carrier.Country!.Name}
                        },
                        Size = new {c.Size.Height, c.Size.Width}
                    })
                    .ToList()
            })
            .ToListAsync();

        await Verify(rows);
    }

    // A crate with no carrier has no licence, in an object as flat: the value reads as null, and the
    // object is there with nothing in it.
    [Test]
    public async Task AValueOfARowThatIsNotThereReadsAsNull()
    {
        await using var context = model.Open();

        var rows = await Depots(context)
            .Where(_ => _.Id == 1)
            .Select(_ => new
            {
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Flat = (int?) c.Carrier!.Licence,
                        Carrier = new {Licence = (int?) c.Carrier.Licence}
                    })
                    .ToList()
            })
            .ToListAsync();

        await Assert.That(rows.Single().Crates.OrderBy(_ => _.Code).Select(_ => (_.Flat, _.Carrier.Licence)))
            .IsEquivalentTo([((int?) 11, (int?) 11), (null, null)], CollectionOrdering.Matching);
    }

    // The second crate's broker is not approved, so nothing read through it is shown: in an object as
    // flat, of the broker and of the country beyond it.
    [Test]
    public async Task AnElementsObjectIsReadThroughItsPolicy()
    {
        await using var context = model.Open();

        var rows = await Depots(context)
            .Where(_ => _.Id == 1)
            .Select(_ => new
            {
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Flat = c.Broker!.Name,
                        Broker = new
                        {
                            c.Broker.Name,
                            Grade = (int?) c.Broker.Grade,
                            Country = new
                            {
                                Id = (int?) c.Broker.Country!.Id,
                                c.Broker.Country.Name
                            }
                        }
                    })
                    .ToList()
            })
            .ToListAsync();

        var crates = rows.Single().Crates.OrderBy(_ => _.Code).ToList();
        using (Assert.Multiple())
        {
            await Assert.That(crates.Select(_ => _.Flat)).IsEquivalentTo(["Hale", null], CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Broker.Name)).IsEquivalentTo(["Hale", null], CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Broker.Grade)).IsEquivalentTo(new int?[] {7, null}, CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Broker.Country.Id)).IsEquivalentTo(new int?[] {1, null}, CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Broker.Country.Name)).IsEquivalentTo(["Norway", null], CollectionOrdering.Matching);
        }
    }

    // The same of a mask: the second crate stands in a bay whose inspector nobody is shown.
    [Test]
    public async Task AnElementsObjectIsReadThroughItsMask()
    {
        await using var context = model.Open();

        var rows = await Depots(context)
            .Where(_ => _.Id == 1)
            .Select(_ => new
            {
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Flat = c.Inspector!.Name,
                        Inspector = new
                        {
                            c.Inspector.Name,
                            Badge = (int?) c.Inspector.Badge,
                            Country = new {c.Inspector.Country!.Name}
                        }
                    })
                    .ToList()
            })
            .ToListAsync();

        var crates = rows.Single().Crates.OrderBy(_ => _.Code).ToList();
        using (Assert.Multiple())
        {
            await Assert.That(crates.Select(_ => _.Flat)).IsEquivalentTo(["Ines", null], CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Inspector.Name)).IsEquivalentTo(["Ines", null], CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Inspector.Badge)).IsEquivalentTo(new int?[] {501, null}, CollectionOrdering.Matching);
            await Assert.That(crates.Select(_ => _.Inspector.Country.Name)).IsEquivalentTo(["Norway", null], CollectionOrdering.Matching);
        }
    }

    // The same two of the row itself, an object further in than either was reached before.
    [Test]
    public async Task ARowsObjectsAreReadThroughPolicyAndMaskAtEveryDepth()
    {
        await using var context = model.Open();

        var rows = await Crates(context)
            .Where(_ => _.Id < 3)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                Broker = new
                {
                    Grade = (int?) _.Broker!.Grade,
                    Country = new {Id = (int?) _.Broker.Country!.Id}
                },
                Inspector = new
                {
                    Badge = (int?) _.Inspector!.Badge,
                    Country = new {Id = (int?) _.Inspector.Country!.Id}
                }
            })
            .ToListAsync();

        await Assert.That(rows.Select(_ => (_.Broker.Grade, _.Broker.Country.Id, _.Inspector.Badge, _.Inspector.Country.Id)))
            .IsEquivalentTo([((int?) 7, (int?) 1, (int?) 501, (int?) 1), (null, null, null, null)], CollectionOrdering.Matching);
    }

    // The writer that streams rows and the one that shapes them first say the same thing byte for byte,
    // for a list, a page and a single row, and for elements that differ in shape alone.
    [Test]
    public async Task BothWritersWriteTheSameBytes()
    {
        await using var context = model.Open();
        var nested = Depots(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Name,
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Carrier = new
                        {
                            Country = new {c.Carrier!.Country!.Name},
                            c.Carrier.Name
                        },
                        c.Label
                    })
                    .ToList()
            })
            .ToScryRequest();
        var flat = Depots(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Name,
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        c.Carrier!.Name,
                        c.Label
                    })
                    .ToList()
            })
            .ToScryRequest();

        QueryRequest[] requests =
        [
            nested,
            flat,
            nested with {Pipeline = [.. nested.Pipeline, new PageOp(2, null)]},
            nested with {Pipeline = [.. nested.Pipeline, new FirstOp(OrDefault: false)]}
        ];

        foreach (var request in requests)
        {
            var output = new ArrayBufferWriter<byte>();
            await model.Processor.TryExecuteBufferedAsync(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary(), output);
            var general = JsonSerializer.Serialize(model.Processor.Execute(request, context), ScryJson.Options);

            await Assert.That(Encoding.UTF8.GetString(output.WrittenSpan)).IsEqualTo(general);
        }
    }

    // Marked values are marked wherever they are read: one returned may not be stored, and a constant
    // compared against one may not travel in an address.
    [Test]
    public async Task ASensitiveMemberInsideAnElementsObjectIsStillSensitive()
    {
        await using var context = model.Open();
        var returned = Depots(context)
            .Select(_ => new
            {
                Crates = _.Crates.Select(c => new {Carrier = new {c.Carrier!.Contact}}).ToList()
            })
            .ToScryRequest();
        var compared = Depots(context)
            .Select(_ => new
            {
                Crates = _.Crates.Select(c => new {Carrier = new {Known = c.Carrier!.Contact == "555"}}).ToList()
            })
            .ToScryRequest();

        IHeaderDictionary headers = new HeaderDictionary();
        model.Processor.Execute(returned, context, EmptyServiceProvider.Instance, new HeaderDictionary(), headers, binary: null, fromUrl: true);
        var exception = Assert.Throws<ScryValidationException>(
            () => model.Processor.Execute(compared, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary(), binary: null, fromUrl: true));

        using (Assert.Multiple())
        {
            await Assert.That(headers.CacheControl.ToString()).Contains("no-store");
            await Assert.That(exception.RequiresBody).IsTrue();
        }
    }

    // What an element's object reads is recorded as read, and recording it moves no byte of the answer.
    [Test]
    public async Task WhatAnElementsObjectReadsIsRecorded()
    {
        await using var context = model.Open();
        var store = new ScryMemoryDisclosureStore();
        var audited = NestingModel.Create(options => options.UseDisclosureAudit(
            store,
            disclosure =>
            {
                disclosure.Caller = _ => Disclosures.Caller;
                disclosure.Clock = new SteppingClock();
            }));
        var request = Depots(context)
            .OrderBy(_ => _.Id)
            .Select(_ => new
            {
                _.Name,
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Carrier = new
                        {
                            c.Carrier!.Name,
                            Country = new {c.Carrier.Country!.Name}
                        }
                    })
                    .ToList()
            })
            .ToScryRequest();

        var recorded = new ArrayBufferWriter<byte>();
        var unrecorded = new ArrayBufferWriter<byte>();
        await audited.TryExecuteBufferedAsync(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary(), recorded);
        await model.Processor.TryExecuteBufferedAsync(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary(), unrecorded);

        await Assert.That(Encoding.UTF8.GetString(recorded.WrittenSpan)).IsEqualTo(Encoding.UTF8.GetString(unrecorded.WrittenSpan));
        await Verify(await Disclosures.Shape(store));
    }

    [Test]
    public async Task AnObjectInsideAnElementRendersAsItWasWritten()
    {
        await using var context = model.Open();
        var request = Depots(context)
            .Select(_ => new
            {
                _.Name,
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Carrier = new
                        {
                            c.Carrier!.Name,
                            Country = new {c.Carrier.Country!.Name}
                        }
                    })
                    .ToList()
            })
            .ToScryRequest();

        await Assert.That(ScryQueryRenderer.TryRender(request, out var code)).IsTrue();
        await Assert.That(code!).Contains("Carrier = new { x.Carrier.Name, Country = new { x.Carrier.Country.Name } }");
    }

    // An object reads one navigation, and an object inside it a navigation of that one. Anything else
    // has no path to send it under.
    [Test]
    public async Task AnObjectOfItsOwnRowIsRefused()
    {
        await using var context = model.Open();

        var inside = Assert.Throws<NotSupportedException>(() =>
            Crates(context)
                .Select(_ => new {Carrier = new {_.Carrier!.Id, Names = new {_.Carrier.Name}}})
                .ToScryRequest());
        var element = Assert.Throws<NotSupportedException>(() =>
            Depots(context)
                .Select(_ => new {Crates = _.Crates.Select(c => new {c.Code, Again = new {c.Code, c.Bay}}).ToList()})
                .ToScryRequest());

        using (Assert.Multiple())
        {
            await Assert.That(inside.Message).Contains("from a navigation of that one");
            await Assert.That(element.Message).Contains("from a single navigation property");
        }
    }

    // A list is a member of the row and of nothing inside it: refused by name on the client, and by
    // position where the wire carries one all the same.
    [Test]
    public async Task AListInsideAnElementIsRefused()
    {
        await using var context = model.Open();

        var written = Assert.Throws<NotSupportedException>(() =>
            Depots(context)
                .Select(_ => new
                {
                    Crates = _.Crates
                        .Select(c => new
                        {
                            c.Code,
                            Beside = c.Depot!.Crates.Select(other => other.Code).ToList()
                        })
                        .ToList()
                })
                .ToScryRequest());
        var deeper = Assert.Throws<NotSupportedException>(() =>
            Depots(context)
                .Select(_ => new
                {
                    Crates = _.Crates
                        .Select(c => new
                        {
                            c.Code,
                            Depot = new
                            {
                                c.Depot!.Name,
                                Codes = c.Depot.Crates.Select(other => other.Code).ToList()
                            }
                        })
                        .ToList()
                })
                .ToScryRequest());

        var codes = new ProjectionMember("Codes", new CollectionValue(["Crates"], Selector: new MemberNode(["Code"])));
        var list = Refused(new NestedValue(["Depot"], new([codes])));
        var direct = Refused(new CollectionValue(["Depot", "Crates"], Selector: new MemberNode(["Code"])));

        using (Assert.Multiple())
        {
            await Assert.That(written.Message).Contains("'Beside' returns a collection inside an element of 'Crates'");
            await Assert.That(deeper.Message).Contains("'Codes' returns a collection inside an element of 'Crates'");
            await Assert.That(list).Contains("cannot hold another collection");
            await Assert.That(direct).Contains("cannot hold another collection");
        }
    }

    // What an element may not read flat it may not read in an object either.
    [Test]
    public async Task AnObjectInsideAnElementIsHeldToTheElementsRules()
    {
        using (Assert.Multiple())
        {
            await Assert.That(Refused(Nested(["Depot"], new SubqueryNode(["Crates"], SubqueryFn.Count)))).Contains("inside another subquery");
            await Assert.That(Refused(Nested(["Carrier"], new InSourceNode(new MemberNode(["Name"]), "Country", new MemberNode(["Name"]))))).Contains("may not appear inside a subquery");
            await Assert.That(Refused(Nested(["Carrier"], new ConstNode("1", ClrTypeTag.Int32)))).Contains("must read at least one member");
            await Assert.That(Refused(Nested(["Carrier"], new MemberNode(["Terms"])))).Contains("'Terms' is not allow-listed");
            await Assert.That(Refused(Nested(["Code"], new MemberNode(["Length"])))).Contains("is not a navigation");
            await Assert.That(Refused(new NestedValue([], new([new("Code", new NodeValue(new MemberNode(["Code"])))])))).Contains("empty member path");
            await Assert.That(Refused(new NestedValue(["Carrier"], new([])))).Contains("at least one member");
            await Assert.That(Refused(new NestedValue(
                ["Carrier"],
                new(
                [
                    new("Name", new NodeValue(new MemberNode(["Name"]))),
                    new("name", new NodeValue(new MemberNode(["Name"])))
                ])))).Contains("named more than once");
            await Assert.That(Refused(new NestedValue(
                ["Carrier"],
                new([new("$bin", new NodeValue(new MemberNode(["Name"])))])))).Contains("starts with '$'");
        }
    }

    // Counted from the row: the step to the collection, and every step of every object inside its
    // elements, so nesting in a list reaches no further than nesting without one.
    [Test]
    public async Task NestingInsideAnElementIsBoundedInHops()
    {
        await using var context = model.Open();
        var narrow = NestingModel.Create(_ => _.MaxNavigationDepth = 2);
        var country = Nested(["Country"], new MemberNode(["Name"]));

        // Two hops: the crates, and a crate's carrier.
        narrow.Execute(Holding(Nested(["Carrier"], new MemberNode(["Name"]))), context);

        // Three, in two objects and in one.
        var apart = Assert.Throws<ScryValidationException>(
            () => narrow.Execute(Holding(new NestedValue(["Carrier"], new([new("Country", country)]))), context));
        var together = Assert.Throws<ScryValidationException>(
            () => narrow.Execute(Holding(Nested(["Carrier", "Country"], new MemberNode(["Name"]))), context));

        using (Assert.Multiple())
        {
            await Assert.That(apart.Message).Contains("Projection nesting is too deep");
            await Assert.That(together.Message).Contains("Projection nesting is too deep");
        }
    }

    // Each object is a member, and so is everything in it.
    [Test]
    public async Task EveryMemberOfEveryObjectIsCounted()
    {
        await using var context = model.Open();
        var request = Depots(context)
            .Select(_ => new
            {
                Crates = _.Crates
                    .Select(c => new
                    {
                        c.Code,
                        Carrier = new {c.Carrier!.Name}
                    })
                    .ToList()
            })
            .ToScryRequest();

        NestingModel.Create(_ => _.MaxProjectionMembers = 4).Execute(request, context);
        var exception = Assert.Throws<ScryValidationException>(
            () => NestingModel.Create(_ => _.MaxProjectionMembers = 3).Execute(request, context));

        await Assert.That(exception.Message).Contains("exceeds the maximum of 3 members");
    }

    static IQueryable<CrateModel> Crates(DbContext context) =>
        model.Client(context).Source<CrateModel>("Crate");

    static IQueryable<DepotModel> Depots(DbContext context) =>
        model.Client(context).Source<DepotModel>("Depot");

    static NestedValue Nested(IReadOnlyList<string> path, Node leaf) =>
        new(path, new([new("Leaf", new NodeValue(leaf))]));

    // A depot's crates, each an object of its code and the value given.
    static QueryRequest Holding(ProjectionValue value) =>
        QueryRequest.Create(
            "Depot",
            [
                new SelectOp(new(
                [
                    new("Crates", new CollectionValue(
                        ["Crates"],
                        Projection: new(
                        [
                            new("Code", new NodeValue(new MemberNode(["Code"]))),
                            new("Value", value)
                        ])))
                ]))
            ]);

    // What the server says of one it will not answer.
    static string Refused(ProjectionValue value)
    {
        using var context = model.Open();
        return Assert.Throws<ScryValidationException>(() => model.Processor.Execute(Holding(value), context)).Message;
    }

    static string Projection(QueryRequest request)
    {
        var json = JsonSerializer.SerializeToElement(request, ScryJson.Options);
        return json.GetProperty("pipeline").EnumerateArray()
            .Single(_ => _.GetProperty("$type").GetString() == "select")
            .GetProperty("projection")
            .GetProperty("members")
            .GetRawText();
    }
}
