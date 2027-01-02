/// <summary>
/// What a changed model means for the clients already in the field. Each of these is a client generated
/// from the test model as it might have been before, which is today's description with something
/// changed back, and what that client sends.
/// </summary>
public class ClientCheckTests
{
    static ScryIntrospection today = Processor().Describe();

    // The model the corpus is written against, under the options it needs: nothing in it is a break, and
    // no filter in it is one when it is the only filter sent.
    [Test]
    public async Task EveryShapeAClientCanWriteIsFineAgainstItsOwnModel()
    {
        var options = new ScryOptions(typeof(TestContext));
        options.AddPocoSource<Holiday>(_ => Holiday.Seed());
        Corpus(options);
        var validator = new QueryValidator(Schema.Build(options), options);
        var usage = new ScryMemoryUsageStore();
        usage.AddClient(today, "2027.1");
        var refused = 0;
        var accepted = 0;
        foreach (var entry in (await WireShapeTests.Groups()).SelectMany(_ => _.Entries))
        {
            try
            {
                validator.Validate(entry.Request);
            }
            catch (ScryValidationException)
            {
                // The translator lets a few through that only a server can refuse, and no client has one
                // of those answered.
                refused++;
                continue;
            }

            usage.Add(entry.Request with {Stamp = today.SchemaStamp});
            accepted++;
        }

        var report = Processor(Corpus).CheckClients(usage.Read());

        using (Assert.Multiple())
        {
            await Assert.That(accepted).IsGreaterThan(160);
            await Assert.That(refused).IsLessThan(5);
            await Assert.That(report.Incomplete).IsEmpty();
            await Assert.That(report.Breaks.Select(_ => _.Message)).IsEmpty();
            await Assert.That(report.Risks.Select(_ => _.Message)).IsEmpty();
        }
    }

    // With its filters taken out, a side that had nothing else has no operators, which the validator
    // refuses a list of: so it is kept with no list. The corpus has a join's side like this and no set
    // operand.
    [Test]
    public async Task ASideThatWasOnlyFilteredIsStillAccepted()
    {
        var filter = new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Region"]), new ConstNode("North", ClrTypeTag.String)));
        var union = Query(
            "Order",
            Returning("Region"),
            new SetOp(SetKind.Union, "Order", Returning("Region").Projection)
            {
                OperandOps = [filter]
            });
        var usage = Usage(Before());
        usage.Add(union);

        var shape = usage.Read().Clients.Single().Shapes.Single();
        var report = Processor().CheckClients(usage.Read());

        using (Assert.Multiple())
        {
            await Assert.That(shape.Shape).DoesNotContain("operandOps");
            await Assert.That(shape.Conditions.Single().Condition).StartsWith("""{"at":[1,0],""");
            await Assert.That(report.Breaks.Select(_ => _.Message)).IsEmpty();
        }
    }

    // What a test of a model is written as, in an application's own tests.
    [Test]
    public async Task EveryClientStillWorks()
    {
        using var directory = new TemporaryFolder();
        var path = directory.File;
        var clientUsage = new ScryMemoryUsageStore();
        clientUsage.AddClient(
            Before(_ => With(_, "EmployeeQueryModel", Member("Nickname", "string"))),
            "2026.4");
        clientUsage.Add(Select("Employee", "FullName", "Nickname"));
        clientUsage.Export(path);
        var processor = Processor();

        // begin-snippet: clientCheckTest
        var report = processor.CheckClients(ScryClientUsage.Load(path));

        await Verify(report.ToString());
        // end-snippet
    }

    // The same report over a smaller model, so that the whole of its text is on one page.
    [Test]
    public async Task ARemovedMemberIsABreakWhicheverWayItIsRead()
    {
        var before = Before(_ => With(
            _,
            "EmployeeQueryModel",
            Member("Nickname", "string"),
            Member("Badge", "string"),
            Member("Salary", "decimal")));

        // Two of them returned by one query, one only filtered by, and one reached through a navigation.
        var report = Check(
            before,
            Select("Employee", "Id", "Nickname", "Badge"),
            Query(
                "Employee",
                new WhereOp(new BinaryNode(BinaryOp.GreaterThan, new MemberNode(["Salary"]), new ConstNode("1", ClrTypeTag.Decimal))),
                Returning("Id")),
            Query(
                "Department",
                new OrderByOp(new MemberNode(["Name"]), Descending: false),
                new JoinOp(
                    "Employee",
                    JoinKind.Inner,
                    new MemberNode(["Id"]),
                    new MemberNode(["DepartmentId"]),
                    [new("Nickname", JoinSide.Inner, ["Nickname"]), new("Department", JoinSide.Outer, ["Name"])])));

        await Breaks(report,
            "Department: Property 'Nickname' is not allow-listed on 'Employee'.",
            "Employee: Property 'Badge' is not allow-listed on 'Employee'.",
            "Employee: Property 'Nickname' is not allow-listed on 'Employee'.",
            "Employee: Property 'Salary' is not allow-listed on 'Employee'.");
        await Assert.That(report.Breaks.Single(_ => _.Message.Contains("Salary")).Sent).Contains("\"Salary\"");
    }

    [Test]
    public async Task ARemovedSourceIsABreak()
    {
        var before = Before(_ => _ with
        {
            Sources = [.. _.Sources, new("Payslip", "Entity", "PayslipQueryModel")],
            Types = [.. _.Types, new("PayslipQueryModel", [Member("Id", "int")])]
        });

        var report = Check(
            before,
            Select("Payslip", "Id"),
            Query(
                "Employee",
                new WhereOp(new InSourceNode(new MemberNode(["Id"]), "Payslip", new MemberNode(["Id"]), Predicate: null)),
                Returning("Id")));

        await Breaks(report,
            "Employee: Unknown source 'Payslip'.",
            "Payslip: Unknown source 'Payslip'.");
    }

    [Test]
    public async Task ARemovedCommandAndARemovedPropertyAreBreaks()
    {
        var before = Before(_ => _ with
        {
            Commands =
            [
                .. _.Commands.Select(command => command.Name == "RenameShift"
                    ? command with {Properties = [.. command.Properties, Member("Reason", "string")]}
                    : command),
                new("SplitShift", [Member("Id", "int")])
            ]
        });
        var usage = Usage(before);
        usage.Add(Command("SplitShift", new {id = 1}));
        usage.Add(Command("RenameShift", new {id = 1, name = "Late", reason = "Swapped"}));
        usage.Add(Command("CloseShift", new {id = 1}));

        var report = Processor(Commands).CheckClients(usage.Read());

        await Breaks(report,
            "RenameShift: The payload of command 'RenameShift' carries 'reason', which the command does not have.",
            "SplitShift: Unknown command 'SplitShift'.");

        // A server that stopped serving commands refuses them all.
        var off = Processor().CheckClients(usage.Read());
        await Assert.That(off.Breaks.Select(_ => _.Message))
            .Contains("CloseShift: Command 'CloseShift' is not available on this server.");
    }

    [Test]
    public async Task ARemovedAttachmentIsABreak()
    {
        var usage = Usage(Before());
        AddAttachment(usage, "Contract", "Scan", "Id");
        AddAttachment(usage, "Contract", "Document", "Id");
        AddAttachment(usage, "Contract", "Document", "Id", "Version");

        var report = Processor().CheckClients(usage.Read());

        await Assert.That(report.Breaks).Count().IsEqualTo(2);
        await Assert.That(report.Breaks.Select(_ => _.Sent!)).IsEquivalentTo(
        [
            """{"source":"Contract","member":"Document","keys":["Id","Version"]}""",
            """{"source":"Contract","member":"Scan","keys":["Id"]}"""
        ]);
    }

    // A server that asks for less than its clients do: each number was kept beside the shape it was
    // taken out of.
    [Test]
    public async Task ALoweredLimitIsABreak()
    {
        var usage = Usage(Before());
        usage.Add(
            Query(
                "Employee",
                new WhereOp(
                    new CallNode(
                        KnownFunction.In,
                        new MemberNode(["Id"]),
                        [.. Enumerable.Range(1, 30).Select(_ => new ConstNode(_.ToString(CultureInfo.InvariantCulture), ClrTypeTag.Int32))])),
                new OrderByOp(new MemberNode(["Id"]), Descending: false),
                new TakeOp(500),
                Returning("Id")));

        await Assert.That(Processor().CheckClients(usage.Read()).Breaks).IsEmpty();

        var report = Processor(options =>
            {
                options.MaxPageSize = 100;
                options.MaxInValues = 20;
                options.MaxExpressionNodes = 25;
            })
            .CheckClients(usage.Read());

        await Breaks(report,
            "Employee: A Contains set of 30 values exceeds the maximum of 20.",
            "Employee: Asking for 500 rows exceeds the maximum page size of 100.",
            "Employee: The request carries 34 expression nodes, more than the maximum of 25.");
    }

    // Order.Code was a number once. What compares it for equality is let through by the validator, since
    // any constant reads as text; what compares it otherwise is refused.
    [Test]
    public async Task ARetypeTheValidatorLetsThroughIsARisk()
    {
        var before = Before(_ => WithType(_, "OrderQueryModel", "Code", "int"));
        var equality = Query(
            "Order",
            new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Code"]), new ConstNode("40", ClrTypeTag.Int32))),
            Returning("Id"));

        var report = Check(before, equality);

        using (Assert.Multiple())
        {
            await Assert.That(report.Breaks).IsEmpty();
            await Assert.That(report.Risks.Single().Message).IsEqualTo("Order.Code: was int, is string");
            await Assert.That(report.Risks.Single().Client).IsEqualTo("2026.4");
        }
    }

    // A retype of something no client reads is no risk to any, and one it returns is.
    [Test]
    public async Task ARetypeIsARiskOnlyWhereItIsRead()
    {
        var before = Before(_ => WithType(_, "OrderQueryModel", "Amount", "double"));

        await Risks(Check(before, Select("Order", "Id")));
        await Risks(Check(before, Select("Order", "Amount")), "Order.Amount: was double, is decimal");

        // Behind a navigation, and in the other side of a join.
        await Risks(
            Check(before, Query("OrderLine", Reaching("Order", "Amount"))),
            "Order.Amount: was double, is decimal");
        await Risks(
            Check(
                before,
                Query(
                    "Employee",
                    new JoinOp("Order", JoinKind.Inner, new MemberNode(["Id"]), new MemberNode(["Id"]), [new("Total", JoinSide.Inner, ["Amount"])]))),
            "Order.Amount: was double, is decimal");
    }

    [Test]
    public async Task AMemberMaskedSinceIsARisk()
    {
        // A value is described as its nullable once it is masked. A string's description is the same
        // with a null in it, so the mask itself is what says so.
        var before = Before(_ => WithType(
            Edit(_, "EngagementQueryModel", "BankAccount", member => member with {IsMasked = false}),
            "EngagementQueryModel",
            "Rate",
            "decimal"));

        await Risks(
            Check(before, Select("Engagement", "Rate", "BankAccount")),
            "Engagement.BankAccount: is masked, so can be null",
            "Engagement.Rate: was decimal, is decimal?");
    }

    // A client whose own type for it holds a null reads one without trouble, and a hidden collection is an
    // empty one. A row that can be hidden takes whatever is read through it along.
    [Test]
    public async Task AMaskIsARiskOnlyWhereItHandsOverANullNobodySaid()
    {
        var allowances = new SelectOp(new([new("Allowances", new CollectionValue(["Allowances"], Selector: new ElementNode()))]));

        await Risks(Check(Unmasked("Rate"), Select("Engagement", "Rate")));
        await Risks(Check(Unmasked("Allowances"), Query("Engagement", allowances)));
        await Risks(
            Check(Unmasked("Department"), Query("Engagement", Reaching("Department", "Name"))),
            "Engagement.Department: is masked, so can be null");

        static ScryIntrospection Unmasked(string member) =>
            Before(_ => Edit(_, "EngagementQueryModel", member, _ => _ with {IsMasked = false}));
    }

    // A client sends no value it does not know, and reads back only what the server has: so a value
    // gained is a risk where the member comes back, and nowhere else.
    [Test]
    public async Task AnEnumValueAddedIsARiskOnlyWhereTheMemberIsReturned()
    {
        var before = Before(_ => WithValues(_, "Status", _ => _.Where(value => value != "PartTime")));
        var filtered = Query(
            "Employee",
            new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Status"]), new ConstNode("FullTime", ClrTypeTag.Enum))),
            Returning("Name"));

        await Risks(Check(before, filtered));
        await Risks(Check(before, Select("Employee", "Status")), "Status: gained PartTime, and Employee.Status is returned");
        await Risks(
            Check(before, Query("Employee", Reaching("Manager", "Status"))),
            "Status: gained PartTime, and Employee.Status is returned");
    }

    // No value is kept, so whether a client asks for this one is not known: it can, since it reads the
    // member. A removed one is sent as a constant the server no longer reads.
    [Test]
    public async Task AnEnumValueRemovedIsARiskWhereverTheMemberIsRead()
    {
        var before = Before(_ => WithValues(_, "Status", _ => _.Append("Intern")));
        var filtered = Query(
            "Employee",
            new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Status"]), new ConstNode("FullTime", ClrTypeTag.Enum))),
            Returning("Name"));

        await Risks(Check(before, Select("Employee", "Name")));
        await Risks(Check(before, filtered), "Status: lost Intern, and Employee.Status is read");
        await Risks(Check(before, Select("Employee", "Status")), "Status: lost Intern, and Employee.Status is returned");
    }

    // C# compiles a comparison with an enum written in place to one with its number, and that is what is
    // sent: so a filter for a value that was renumbered is one for another value, or for none.
    [Test]
    public async Task AnEnumValueRenumberedIsARisk()
    {
        var before = Before(_ => _ with
        {
            Enums =
            [
                .. _.Enums.Select(info => info.Name == "Status"
                    ? info with {Constants = ["0", "5", "2"]}
                    : info)
            ]
        });

        var filtered = Query(
            "Employee",
            new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Status"]), new ConstNode("5", ClrTypeTag.Int32))),
            Returning("Name"));

        await Risks(Check(before, filtered), "Status: PartTime was 5, is 1, and Employee.Status is read");
        await Risks(
            Check(before, Select("Employee", "Status")),
            "Status: PartTime was 5, is 1, and Employee.Status is returned");
    }

    [Test]
    public async Task WhatACommandCarriesAndAnswersWithIsCompared()
    {
        var before = Before(_ => _ with
        {
            Commands =
            [
                .. _.Commands.Select(command =>
                    command.Name switch
                    {
                        "RenameShift" => command with {Properties = [Member("Id", "long"), Member("Name", "string")]},
                        "CreateShift" => command with
                        {
                            Result = command.Result! with
                            {
                                Properties = [.. command.Result.Properties, Member("Number", "int")]
                            }
                        },
                        _ => command
                    })
            ]
        });
        var usage = Usage(before);
        usage.Add(Command("RenameShift", new {id = 1, name = "Late"}));
        usage.Add(Command("CreateShift", new {name = "Late"}));

        await Risks(
            Processor(Commands).CheckClients(usage.Read()),
            "CreateShift's result, Number: is no longer returned",
            "RenameShift.Id: was long, is int");
    }

    // What a file may be is no part of the stamp, so nothing else says that a client was generated with
    // other limits. Only a file the client sends is looked at, and only where less is taken than was.
    [Test]
    public async Task AFileThatMayBeLessThanItWasIsARisk()
    {
        ScryClientReport Sending(object payload, ScryFileInfo scan, ScryFileInfo cover)
        {
            var usage = Usage(
                Before(_ => _ with
                {
                    Commands =
                    [
                        .. _.Commands.Select(command => command with
                        {
                            Properties =
                            [
                                .. command.Properties.Select(property => property.Name switch
                                {
                                    "Scan" => property with {File = scan},
                                    "Cover" => property with {File = cover},
                                    _ => property
                                })
                            ]
                        })
                    ]
                }));
            usage.Add(Command("ScanContract", payload));
            return Processor(Commands).CheckClients(usage.Read());
        }

        var file = new {name = "lease.pdf", contentType = "application/pdf", length = 4};
        var larger = new ScryFileInfo(200_000) {IsOptional = true};

        await Risks(
            Sending(
                new {contractId = 1, scan = file, cover = file},
                new(30_000_000) {ContentTypes = ["application/pdf", "text/plain"]},
                larger),
            "ScanContract.Cover: took up to 200000 bytes, takes up to 100000",
            "ScanContract.Scan: took application/pdf or text/plain, takes application/pdf or image/*",
            "ScanContract.Scan: took up to 30000000 bytes, takes up to 20000000");

        await Risks(
            Sending(new {contractId = 1, scan = file}, new(20_000_000), larger),
            "ScanContract.Scan: took any type, takes application/pdf or image/*");

        await Risks(
            Sending(
                new {contractId = 1, scan = file, cover = file},
                new(1_000) {ContentTypes = ["image/png", "image/*"]},
                new(1_000) {ContentTypes = ["text/plain"]}));
    }

    // Sent without it while it could be, by a client the serializer alone would still take.
    [Test]
    public async Task AFileThatHasToBeSentSinceIsABreak()
    {
        var usage = Usage(Before());
        usage.Add(Command("ScanContract", new {contractId = 1}));

        await Breaks(
            Processor(Commands).CheckClients(usage.Read()),
            "ScanContract: The payload of command 'ScanContract' is missing 'scan'.");
    }

    // Every name kept for older clients, by whether any still asks by it: a source, a member, an enum
    // value and a command. The enum's is in use where the client was generated with it and reads the
    // member it would ask it of.
    [Test]
    public async Task APreviousNameIsInUseOrItIsNot()
    {
        string[] renamed =
        [
            "Freelancer, a previous name of Contractor",
            "Employee.FullName, a previous name of Name",
            "Issue, a previous name of Ticket",
            "ShutShift, a previous name of CloseShift"
        ];
        renamed[0] = $"Status.{renamed[0]}";

        // As it was generated before each of them was renamed.
        var old = Before(_ => WithValues(
            _ with
            {
                Sources = [.. _.Sources.Select(source => source.Name == "Ticket" ? source with {Name = "Issue"} : source)],
                Commands = [.. _.Commands.Select(command => command.Name == "CloseShift" ? command with {Name = "ShutShift"} : command)]
            },
            "Status",
            _ => _.Select(value => value == "Contractor" ? "Freelancer" : value)));
        var usage = Usage(old);
        usage.Add(Select("Employee", "FullName", "Status"));
        usage.Add(Select("Issue", "Name"));
        usage.Add(Command("ShutShift", new {id = 1}));

        var inUse = Processor(Commands).CheckClients(usage.Read());
        using (Assert.Multiple())
        {
            await Assert.That(inUse.Breaks.Select(_ => _.Message)).IsEmpty();
            await Assert.That(inUse.Risks.Select(_ => _.Message)).IsEmpty();
            await Assert.That(inUse.InUse.Select(_ => _.Message)).IsEquivalentTo(renamed);
            foreach (var name in renamed)
            {
                await Assert.That(inUse.NotInUse).DoesNotContain(name);
            }
        }

        // And one generated since, which asks for the same things by the names they have.
        usage = Usage(Before());
        usage.Add(Select("Employee", "Name", "Status"));
        usage.Add(Select("Ticket", "Name"));
        usage.Add(Command("CloseShift", new {id = 1}));

        var notInUse = Processor(Commands).CheckClients(usage.Read());
        using (Assert.Multiple())
        {
            await Assert.That(notInUse.InUse).IsEmpty();
            foreach (var name in renamed)
            {
                await Assert.That(notInUse.NotInUse).Contains(name);
            }
        }
    }

    // Enough to take a member off the surface by: marked first, and removed once nothing asks for it.
    [Test]
    public async Task AnObsoleteMemberIsInUseOrItIsNot()
    {
        const string member = "DepartmentHeadcount.Headcount, marked obsolete";
        const string source = "RegionSummary, marked obsolete";
        const string command = "RenameShift, marked obsolete";

        var usage = Usage(Before());
        usage.Add(Select("DepartmentHeadcount", "Headcount"));
        usage.Add(Select("RegionSummary", "Region"));
        usage.Add(Query("Shift", Returning("CanRenameShift")));
        var inUse = Processor(Commands).CheckClients(usage.Read());

        usage = Usage(Before());
        usage.Add(Select("DepartmentHeadcount", "Department"));
        var notInUse = Processor(Commands).CheckClients(usage.Read());

        using (Assert.Multiple())
        {
            await Assert.That(inUse.InUse.Select(_ => _.Message)).IsEquivalentTo([member, source, command]);
            foreach (var name in (string[]) [member, source, command])
            {
                await Assert.That(inUse.NotInUse).DoesNotContain(name);
                await Assert.That(notInUse.NotInUse).Contains(name);
            }
        }
    }

    // A client something was left out of may have sent anything, so nothing is said to be unused.
    [Test]
    public async Task NothingIsSaidToBeUnusedWhereAClientIsIncomplete()
    {
        var usage = Usage(Before());
        usage.Add(Select("Employee", "Name"));
        usage.Table.Merge(
            [new("before", []) {Incomplete = true}],
            new(10, 10, 10_000, null));

        var report = Processor().CheckClients(usage.Read());

        using (Assert.Multiple())
        {
            await Assert.That(report.Incomplete).IsEquivalentTo(["2026.4"]);
            await Assert.That(report.NotInUse).IsEmpty();
            await Assert.That(report.ToString()).IsEqualTo(
                """
                clients
                  2026.4, incomplete
                breaks
                risks
                in use
                not in use
                  not known, since a client is incomplete

                """.ReplaceLineEndings("\n"));
        }
    }

    // A client that has not been seen for long enough is not one to keep working.
    [Test]
    public async Task WhatWasLastSentBeforeTheDayIsLeftOut()
    {
        var before = Before(_ => With(_, "EmployeeQueryModel", Member("Nickname", "string")));
        var usage = Usage(before);
        usage.AddClient(today, "2027.1");
        usage.Add(Select("Employee", "Nickname"), new(2026, 6, 1));
        usage.Add(Select("Employee", "Name") with {Stamp = today.SchemaStamp}, new(2027, 1, 1));

        var all = Processor().CheckClients(usage.Read());
        var recent = Processor().CheckClients(usage.Read(), since: new(2026, 12, 1));

        using (Assert.Multiple())
        {
            await Assert.That(all.Clients).IsEquivalentTo(["2026.4", "2027.1"], CollectionOrdering.Matching);
            await Assert.That(all.Breaks).Count().IsEqualTo(1);
            await Assert.That(recent.Clients).IsEquivalentTo(["2027.1"]);
            await Assert.That(recent.Breaks).IsEmpty();
        }

        // What a test run exported has no day, and is never too old.
        usage.Add(Select("Employee", "Nickname", "Id"));
        await Assert.That(Processor().CheckClients(usage.Read(), since: new(2026, 12, 1)).Breaks).Count().IsEqualTo(1);
    }

    // Written by hand, or by a later version: said, in the report, and no reason to stop.
    [Test]
    public async Task WhatCannotBeReadIsABreakByItself()
    {
        var usage = new ScryClientUsage(
        [
            new(
                Before(),
                [
                    new(ScryUsageKind.Query, "{}", default),
                    new(ScryUsageKind.Command, "{}", default),
                    new(ScryUsageKind.Query, ScryJson.Serialize(Select("Employee", "Name") with {Stamp = null}), default)
                    {
                        Conditions = [new("""{"at":[9],"where":{"$type":"member","path":"Active"}}""", default), new("{}", default)]
                    }
                ])
        ]);

        var report = Processor().CheckClients(usage);

        using (Assert.Multiple())
        {
            await Assert.That(report.Clients).IsEquivalentTo(["before"]);
            await Assert.That(report.Breaks.Select(_ => _.Message)).All(_ => _.Contains("cannot read"));
            await Assert.That(report.Breaks).Count().IsEqualTo(3);
        }
    }

    static async Task Breaks(ScryClientReport report, params string[] expected) =>
        await Assert.That(report.Breaks.Select(_ => _.Message)).IsEquivalentTo(expected, CollectionOrdering.Matching);

    static async Task Risks(ScryClientReport report, params string[] expected)
    {
        using (Assert.Multiple())
        {
            await Assert.That(report.Breaks.Select(_ => _.Message)).IsEmpty();
            await Assert.That(report.Risks.Select(_ => _.Message)).IsEquivalentTo(expected, CollectionOrdering.Matching);
        }
    }

    static ScryClientReport Check(ScryIntrospection before, params QueryRequest[] requests)
    {
        var usage = Usage(before);
        foreach (var request in requests)
        {
            usage.Add(request);
        }

        return Processor().CheckClients(usage.Read());
    }

    static ScryMemoryUsageStore Usage(ScryIntrospection before)
    {
        var usage = new ScryMemoryUsageStore();
        usage.AddClient(before, "2026.4");
        return usage;
    }

    // Today's model with something of it changed back, under a stamp of its own.
    static ScryIntrospection Before(Func<ScryIntrospection, ScryIntrospection>? change = null)
    {
        var before = today with {SchemaStamp = "before"};
        return change is null ? before : change(before);
    }

    static ScryIntrospection With(ScryIntrospection description, string model, params ScryMemberInfo[] members) =>
        description with
        {
            Types =
            [
                .. description.Types.Select(_ => _.Model == model
                    ? _ with {Members = [.. _.Members, .. members]}
                    : _)
            ]
        };

    static ScryIntrospection Edit(ScryIntrospection description, string model, string member, Func<ScryMemberInfo, ScryMemberInfo> edit) =>
        description with
        {
            Types =
            [
                .. description.Types.Select(type => type.Model == model
                    ? type with {Members = [.. type.Members.Select(_ => _.Name == member ? edit(_) : _)]}
                    : type)
            ]
        };

    static ScryIntrospection WithType(ScryIntrospection description, string model, string member, string type) =>
        Edit(description, model, member, _ => _ with {TypeDisplay = type});

    static ScryIntrospection WithValues(ScryIntrospection description, string name, Func<IEnumerable<string>, IEnumerable<string>> edit) =>
        description with
        {
            // The numbers are left out: a value added or taken away would move those after it.
            Enums = [.. description.Enums.Select(_ => _.Name == name ? _ with {Values = [.. edit(_.Values)], Constants = null} : _)]
        };

    static ScryMemberInfo Member(string name, string type) =>
        new(name, type, NeedsNullDefault: false, IsNavigation: false);

    static QueryRequest Select(string source, params string[] members) =>
        Query(source, Returning(members));

    static QueryRequest Query(string source, params QueryOp[] pipeline) =>
        QueryRequest.Create(source, pipeline, "before");

    static SelectOp Returning(params string[] members) =>
        new(new([.. members.Select(_ => new ProjectionMember(_, new NodeValue(new MemberNode([_]))))]));

    static SelectOp Reaching(params string[] path) =>
        new(new([new("Value", new NodeValue(new MemberNode(path)))]));

    static CommandRequest Command(string name, object payload) =>
        CommandRequest.Create(name, Guid.NewGuid(), JsonSerializer.SerializeToElement(payload), "before");

    static void AddAttachment(ScryMemoryUsageStore usage, string source, string member, params string[] keys) =>
        usage.Table.Add(
            "before",
            UsageForm.Of(AttachmentRequest.Create(source, member, [.. keys.Select(_ => new AttachmentKey("1", ClrTypeTag.Int32))]), keys),
            default,
            new(100, 100, 100_000, null),
            1000);

    static ScryProcessor Processor(Action<ScryOptions>? configure = null) =>
        ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            configure?.Invoke(options);
        });

    static void Corpus(ScryOptions options)
    {
        options.CaseSensitiveCollation = "Latin1_General_CS_AS";
        options.CaseInsensitiveCollation = "Latin1_General_CI_AS";
        options.AllowIgnoringQueryFilters();
    }

    static void Commands(ScryOptions options)
    {
        options.MaxPendingCommands = 100;
        options.AllowIgnoringQueryFilters();
    }
}
