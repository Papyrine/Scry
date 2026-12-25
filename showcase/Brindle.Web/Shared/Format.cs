namespace Brindle.Web.Shared;

/// <summary>How the app writes money, moments and the model's enums. In one place so every page agrees.</summary>
public static class Format
{
    /// <summary>Whole pounds, grouped: £18,500.</summary>
    public static string Money(decimal amount) =>
        $"£{amount.ToString("N0", CultureInfo.InvariantCulture)}";

    /// <summary>A day, as a desk would say it: 14 Dec.</summary>
    public static string Day(DateTimeOffset moment) =>
        moment.ToString("d MMM", CultureInfo.InvariantCulture);

    /// <summary>How far a promise is from now, and on which side of it: Due in 3 days, 2 days overdue.</summary>
    public static string Due(DateTimeOffset due, DateTimeOffset now)
    {
        var days = (int)Math.Floor((due - now).TotalDays);
        return days switch
        {
            < -1 => $"{-days} days overdue",
            -1 => "1 day overdue",
            0 => "Due today",
            1 => "Due tomorrow",
            _ => $"Due in {days} days"
        };
    }

    public static bool Overdue(DateTimeOffset due, DateTimeOffset now) => due < now;

    public static string Status(ClaimStatus status) => status.ToString();

    public static string Loss(LossType loss) => loss.ToString();
}
