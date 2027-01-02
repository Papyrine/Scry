using Scry.Generated;

/// <summary>A command's payload and its result, both of NodaTime's types, over a database of its own.</summary>
[ClassDataSource<PluginHost>(Shared = SharedType.PerClass)]
public class CommandTests(PluginHost host)
{
    ScryQuery Query => host.Query;

    [Test]
    public async Task ThePayloadAndTheResult()
    {
        var departs = new LocalDateTime(2026, 9, 1, 14, 5).PlusTicks(3);
        var scheduled = departs.WithOffset(Offset.FromHoursAndMinutes(9, 30));
        var boards = new LocalTime(13, 20);

        // Finer than a column, which is the handler's affair and nothing a command refuses.
        var reminder = Seed.Start.PlusNanoseconds(1);

        var outcome = await Query.Commands.RescheduleFlight(new()
        {
            Id = 3,
            Departs = departs,
            Boards = boards,
            Scheduled = scheduled,
            Reminders = [Seed.Start, reminder]
        });

        var result = outcome.EnsureCompleted().Value;
        var flight = await Query.Flight.SingleAsync(_ => _.Id == 3);
        using (Assert.Multiple())
        {
            await Assert.That(result.Day).IsEqualTo(departs.Date);
            await Assert.That(result.Departs).IsEqualTo(departs);
            await Assert.That(result.Scheduled).IsEqualTo(scheduled);
            await Assert.That(result.LastReminder).IsEqualTo(reminder);
            await Assert.That(flight!.Departs).IsEqualTo(departs);
            await Assert.That(flight.Boards).IsEqualTo(boards);
            await Assert.That(flight.Scheduled).IsEqualTo(scheduled);
        }
    }

    [Test]
    public async Task WhatIsLeftOutIsNull()
    {
        var before = await Query.Flight.SingleAsync(_ => _.Id == 4);

        var outcome = await Query.Commands.RescheduleFlight(new() {Id = 4, Departs = new(2026, 9, 2, 8, 0)});

        var result = outcome.EnsureCompleted().Value;
        using (Assert.Multiple())
        {
            await Assert.That(result.LastReminder).IsNull();
            await Assert.That(result.Scheduled).IsEqualTo(before!.Scheduled);
        }
    }

    [Test]
    public async Task ATextThatIsNotOneIsRefused()
    {
        using var content = new StringContent(
            """
            {"version":1,"command":"RescheduleFlight","id":"5d0c2b0e-6b43-4a4b-8d3e-6a4e6f0e7a11","payload":{"id":4,"departs":"tomorrow"}}
            """,
            Encoding.UTF8,
            "application/json");
        using var response = await host.Http.PostAsync("/api/query/command", content);

        await Verify(new
            {
                response.StatusCode,
                error = (await response.Content.ReadFromJsonAsync<ScryError>(ScryJson.Options))!.Error
            }).IgnoreParameters();
    }
}
