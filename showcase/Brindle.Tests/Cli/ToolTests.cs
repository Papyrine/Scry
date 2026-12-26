using Brindle.Cli;

/// <summary>
/// The operations tool, run as its <c>Main</c> runs it, against the API in this process. It is a
/// front end like the others: it signs in, asks through the generated client, and is answered as
/// whoever it signed in as.
/// </summary>
[NotInParallel(nameof(ToolTests))]
public class ToolTests
{
    // An application of its own: the tool is made to write here.
    static readonly Lazy<Task<BrindleApp>> tool = new(async () => Stories.Remember(await BrindleApp.Start("Tool")));

    static readonly TimeSpan patience = TimeSpan.FromSeconds(30);

    [Test]
    public async Task ItSaysWhoItIsAskingAs()
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "whoami", "--as", "priya");

        await Assert.That(ran.Code).IsEqualTo(Tool.Done);
        await Assert.That(ran.Output).Contains("Priya Nair (priya)");
        await Assert.That(ran.Output).Contains("Claims adjuster, ");
        await Assert.That(ran.Output).Contains("answered by ");
    }

    [Test]
    public async Task AnAgentsKeyAsksAsThePersonItWasIssuedFor()
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "whoami", "--key", BrindleApp.AgentKey);

        await Assert.That(ran.Code).IsEqualTo(Tool.Done);
        await Assert.That(ran.Output).Contains("(dana)");
        await Assert.That(ran.Output).Contains("asked for by an agent's key");
    }

    [Test]
    public async Task AKeyNobodyIssuedIsRefused()
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "whoami", "--key", "not-a-key");

        await Assert.That(ran.Code).IsEqualTo(Tool.Failed);
        await Assert.That(ran.Output).IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("launch")]
    [Arguments("whoami")]
    [Arguments("whoami --as nobody-at-all")]
    [Arguments("export --as priya --colour red")]
    [Arguments("export --as priya --stage finished")]
    [Arguments("export --as priya --stage 1")]
    [Arguments("export --as priya extra")]
    [Arguments("watch --as priya")]
    [Arguments("watch weather --as priya")]
    [Arguments("watch board --as priya --answers none")]
    [Arguments("screen --as dana")]
    [Arguments("soak --clients 0")]
    [Arguments("whoami --as priya --url not-an-address")]
    public async Task WhatItIsToldWhenTheCommandLineIsWrong(string line)
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, line.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        await Verify(ran)
            .UseParameters(line.Replace(' ', '_'));
    }

    // begin-snippet: brindleCliExportTest
    [Test]
    public async Task TheBoardIsExportedAsItsCallerReadsIt()
    {
        var app = await SharedApp.Instance;

        // Two desks, one command line. Each file is the rows that desk's policies leave it.
        var adjuster = await Terminal.Run(app, "export", "--as", "priya", "--loss", "Storm");
        var supervisor = await Terminal.Run(app, "export", "--as", "marcus", "--loss", "Storm");

        await Assert.That(adjuster.Code).IsEqualTo(Tool.Done);
        var hers = adjuster.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var theirs = supervisor.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(hers.Length).IsGreaterThan(1);
        await Assert.That(theirs.Length).IsGreaterThan(hers.Length);
        await Assert.That(theirs).Contains(hers[1]);
        await Verify(adjuster.Output);
    }
    // end-snippet

    [Test]
    public async Task TheArchiveIsNotExportedForSomeoneWhoMayNotReadIt()
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "export", "--as", "priya", "--stage", "archived");

        // Refused by the server, whole. The header was written before the first row was asked for.
        await Assert.That(ran.Code).IsEqualTo(Tool.Failed);
        await Assert.That(ran.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length).IsEqualTo(1);
        await Assert.That(ran.Error).IsNotEmpty();
    }

    [Test]
    public async Task AFileIsWrittenWholeOrNotAtAll()
    {
        var app = await SharedApp.Instance;
        var folder = Directory.CreateTempSubdirectory("brindle-tool");
        try
        {
            var path = Path.Combine(folder.FullName, "open.csv");

            var ran = await Terminal.Run(app, "export", "--as", "priya", "--out", path);
            await Assert.That(ran.Code).IsEqualTo(Tool.Done);
            var lines = await File.ReadAllLinesAsync(path);
            await Assert.That(ran.Output).Contains($"{lines.Length - 1} claims written to ");

            // Refused: the file from before is as it was, and nothing half-written is left beside it.
            var refused = await Terminal.Run(app, "export", "--as", "priya", "--stage", "archived", "--out", path);
            await Assert.That(refused.Code).IsEqualTo(Tool.Failed);
            await Assert.That(await File.ReadAllLinesAsync(path)).IsEquivalentTo(lines);
            await Assert.That(folder.GetFiles().Length).IsEqualTo(1);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Test]
    public async Task WhatACustomerWroteIsNotAFormulaInTheFile()
    {
        var app = await tool.Value;
        var claim = Stories.Car(app);
        await using (var data = app.NewContext())
        {
            var stored = data.Claims.Single(_ => _.Id == claim);
            stored.Summary = "=HYPERLINK(\"http://example.test\", \"Open me\")";
            await data.SaveChangesAsync();
        }

        var ran = await Terminal.Run(app, "export", "--as", "marcus", "--stage", "closed", "--text", "HYPERLINK");

        var row = ran.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[1];
        await Assert.That(row).Contains(",\"'=HYPERLINK(\"\"http://example.test\"\", \"\"Open me\"\")\",");
    }

    // begin-snippet: brindleCliWatchTest
    [Test]
    public async Task AWatchPrintsAgainWhenTheAnswerChanges()
    {
        var app = await tool.Value;
        var hers = Seeded.OpenClaimOf(app, "harriet", except: Stories.Roof(app));

        // Held open over server-sent events: a test server has no socket to open.
        var terminal = new Terminal(app);
        var watching = terminal.Start("watch", "workload", "--as", "marcus", "--over", "events", "--answers", "2");
        await terminal.Printed("-- answer 1");

        // One fewer open claim in a region, by a command from somebody else.
        var customer = await app.As("harriet");
        await customer.Query.Commands.WithdrawClaim(new() {Id = hers, Reason = "Found the bicycle in the shed."});

        var code = await watching.WaitAsync(patience);
        await Assert.That(code).IsEqualTo(Tool.Done);
        await Assert.That(terminal.Output).Contains("-- answer 2");
    }
    // end-snippet

    [Test]
    public async Task TheBoardIsWatchedAsItsCallerReadsIt()
    {
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "watch", "board", "--as", "harriet", "--over", "events", "--answers", "1");

        // A customer's board is her own claims, in a terminal as anywhere.
        await Assert.That(ran.Code).IsEqualTo(Tool.Done);
        await Verify(ran.Output);
    }

    // begin-snippet: brindleCliScreenTest
    [Test]
    public async Task AClaimIsSentForScreeningAndTheToolWaitsForTheWorker()
    {
        var app = await tool.Value;
        var number = Stories.Number(app, Stories.Burglary(app));

        var ran = await Terminal.Run(app, "screen", number, "--as", "dana");

        await Assert.That(ran.Code).IsEqualTo(Tool.Done);
        await Assert.That(ran.Output).Contains($"Screened: {number}, Jewellery and laptop stolen while away");
        await Assert.That(ran.Output).Contains(" of 100.");
    }
    // end-snippet

    [Test]
    public async Task ScreeningIsNotSentForSomeoneWhoMayNotAskForIt()
    {
        var app = await tool.Value;
        var number = Stories.Number(app, Stories.Burglary(app));

        // Felix reads the claim, and screening is not finance's to ask for. Nothing was sent: the
        // row said so, with the server's reason.
        var finance = await Terminal.Run(app, "screen", number, "--as", "felix");
        await Assert.That(finance.Code).IsEqualTo(Tool.Failed);
        await Assert.That(finance.Error).Contains($"{number} cannot be screened: ");

        // Harriet cannot read it at all, and is told no more than that.
        var customer = await Terminal.Run(app, "screen", number, "--as", "harriet");
        await Assert.That(customer.Code).IsEqualTo(Tool.Failed);
        await Assert.That(customer.Error).Contains($"There is no claim {number} that Harriet");
    }

    // begin-snippet: brindleCliMailboxTest
    [Test]
    public async Task WorkSentFromADeskIsListedInATerminalAndStaysForTheDesk()
    {
        var app = await tool.Value;
        var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));
        var supervisor = await app.As("marcus");
        var approved = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
        await Assert.That(approved.Error).IsNull();

        // Felix sends a payment to the bank from a window that has not yet shown how it ended.
        var finance = await app.As("felix");
        finance.Scry.CommandWait = TimeSpan.FromMilliseconds(50);
        finance.Scry.AcknowledgeOutcomes = false;
        var outcome = await finance.Query.Commands.IssuePayment(new() {Id = payment});
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);

        // His terminal lists it while the worker has it, worded as the window words it.
        // The client stopped waiting before the server did, and the mailbox lists the command from
        // the moment the server answers that it is pending.
        var during = await Terminal.Run(app, "mailbox", "--as", "felix");
        for (var attempt = 0; attempt < 40 && !during.Output.Contains("running  "); attempt++)
        {
            await Task.Delay(25);
            during = await Terminal.Run(app, "mailbox", "--as", "felix");
        }

        await Assert.That(during.Output).Contains($"running  Send payment {payment} to the bank  (sent from elsewhere)");

        // And once it is done, for as long as nobody has said they saw it. Looking twice changes nothing.
        await outcome.Completion;
        var after = await Terminal.Run(app, "mailbox", "--as", "felix");
        var again = await Terminal.Run(app, "mailbox", "--as", "felix");
        await Assert.That(after.Output).Contains($"done     Send payment {payment} to the bank  (sent from elsewhere)");
        await Assert.That(again.Output).IsEqualTo(after.Output);

        // Acknowledged, it is nobody's to be told again.
        await Terminal.Run(app, "mailbox", "--as", "felix", "--acknowledge");
        var cleared = await Terminal.Run(app, "mailbox", "--as", "felix");
        await Assert.That(cleared.Output).Contains("Nothing is running, and nothing has finished unseen.");
    }
    // end-snippet

    [Test]
    public async Task ASoakAsksAsTheAppDoesAndCountsWhatItWasAnswered()
    {
        // Not a measurement: a fixed, small number of rounds, to say the command works and that
        // every request it makes is answered. Its timings are not looked at.
        var app = await SharedApp.Instance;

        var ran = await Terminal.Run(app, "soak", "--clients", "3", "--rounds", "2", "--as", "priya,marcus,dana");

        await Assert.That(ran.Code).IsEqualTo(Tool.Done);
        await Assert.That(Regex.IsMatch(ran.Output, @"Board\s+6\s+0\s")).IsTrue();
        await Assert.That(Regex.IsMatch(ran.Output, @"Dashboard\s+6\s+0\s")).IsTrue();
        await Assert.That(Regex.IsMatch(ran.Output, @"Claim file\s+6\s+0\s")).IsTrue();
        await Assert.That(ran.Output).Contains("18 requests from 3 clients in ");
    }
}
