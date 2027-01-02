/// <summary>
/// The text each value crosses as, which is part of the wire contract. What a whole request and a whole
/// answer look like is in <c>TypeScript/requests.verified.json</c>, which both clients are held to.
/// </summary>
public class WireTests
{
    // Every form reads back as the value it was written from, at both ends of each type and to the
    // nanosecond, through the serializer both sides share.
    [Test]
    public async Task EachValueReadsBackAsItself()
    {
        await Round(Instant.MinValue, "-9998-01-01T00:00:00Z");
        await Round(Instant.MaxValue, "9999-12-31T23:59:59.999999999Z");
        await Round(NodaConstants.UnixEpoch, "1970-01-01T00:00:00Z");
        await Round(Seed.Start.PlusNanoseconds(1), "2026-01-02T03:04:05.000000001Z");
        await Round(LocalDate.MinIsoValue, "-9998-01-01");
        await Round(new LocalDate(0, 1, 2), "0000-01-02");
        await Round(LocalDate.MaxIsoValue, "9999-12-31");
        await Round(LocalTime.Midnight, "00:00:00");
        await Round(LocalTime.MaxValue, "23:59:59.999999999");
        await Round(new LocalDateTime(2026, 1, 2, 3, 4, 5).PlusNanoseconds(120000000), "2026-01-02T03:04:05.12");
        await Round(new LocalDateTime(2026, 1, 2, 3, 4).WithOffset(Offset.Zero), "2026-01-02T03:04:00Z");
        await Round(new LocalDateTime(2026, 1, 2, 3, 4).WithOffset(Offset.FromHoursAndMinutes(-9, -30)), "2026-01-02T03:04:00-09:30");
        await Round(new LocalDateTime(2026, 1, 2, 3, 4).WithOffset(Offset.MaxValue), "2026-01-02T03:04:00+18:00");
    }

    static async Task Round<T>(T value, string text)
        where T : struct
    {
        var json = JsonSerializer.Serialize(value, ScryJson.Options);
        using (Assert.Multiple())
        {
            await Assert.That(JsonSerializer.Deserialize<string>(json)).IsEqualTo(text);
            await Assert.That(JsonSerializer.Deserialize<T>(json, ScryJson.Options)).IsEqualTo(value);
            await Assert.That(JsonSerializer.Deserialize<T?>("null", ScryJson.Options)).IsNull();
        }
    }
}
