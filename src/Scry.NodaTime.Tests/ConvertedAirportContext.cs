using Airport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

// begin-snippet: nodaTimeConverters
/// <summary>The same model with no plugin: each type is stored as the .NET one it converts to.</summary>
public class ConvertedAirportContext(DbContextOptions<ConvertedAirportContext> options) :
    AirportContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<Instant>().HaveConversion<InstantConverter>();
        builder.Properties<LocalDate>().HaveConversion<LocalDateConverter>();
        builder.Properties<LocalTime>().HaveConversion<LocalTimeConverter>();
        builder.Properties<LocalDateTime>().HaveConversion<LocalDateTimeConverter>();
        builder.Properties<OffsetDateTime>().HaveConversion<OffsetDateTimeConverter>();
    }

    class InstantConverter() :
        ValueConverter<Instant, DateTime>(
            _ => _.ToDateTimeUtc(),
            _ => Instant.FromDateTimeUtc(DateTime.SpecifyKind(_, DateTimeKind.Utc)));

    class LocalDateConverter() :
        ValueConverter<LocalDate, DateOnly>(
            _ => _.ToDateOnly(),
            _ => LocalDate.FromDateOnly(_));

    class LocalTimeConverter() :
        ValueConverter<LocalTime, TimeOnly>(
            _ => _.ToTimeOnly(),
            _ => LocalTime.FromTimeOnly(_));

    class LocalDateTimeConverter() :
        ValueConverter<LocalDateTime, DateTime>(
            _ => _.ToDateTimeUnspecified(),
            _ => LocalDateTime.FromDateTime(_));

    class OffsetDateTimeConverter() :
        ValueConverter<OffsetDateTime, DateTimeOffset>(
            _ => _.ToDateTimeOffset(),
            _ => OffsetDateTime.FromDateTimeOffset(_));
}
// end-snippet
