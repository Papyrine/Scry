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

    /// <summary>A date with its year, for one that may be long ago: 14 Dec 2026.</summary>
    public static string Date(DateOnly date) =>
        date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>A moment to the minute, in UTC: 14 Dec 2026, 09:30.</summary>
    public static string Moment(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A length of time to the minute: 5 minutes, and never less than 1.</summary>
    public static string Minutes(TimeSpan time)
    {
        var minutes = Math.Max(1, (int)Math.Round(time.TotalMinutes));
        return minutes == 1 ? "1 minute" : $"{minutes.ToString(CultureInfo.InvariantCulture)} minutes";
    }

    /// <summary>A file's size as a person reads one: 840 KB, 1.4 MB.</summary>
    public static string Size(long bytes) =>
        bytes < 1_000_000
            ? $"{Math.Max(1, bytes / 1000).ToString(CultureInfo.InvariantCulture)} KB"
            : $"{(bytes / 1_000_000m).ToString("0.0", CultureInfo.InvariantCulture)} MB";

    public static string Status(ClaimStatus status) => status.ToString();

    /// <summary>
    /// Whether a claim is still being worked. A closed claim keeps the date its last promise ran out,
    /// and no page says how late that is.
    /// </summary>
    public static bool Open(ClaimStatus status) =>
        status is ClaimStatus.Lodged or ClaimStatus.Assessing or ClaimStatus.Approved;

    public static string Loss(LossType loss) => loss.ToString();

    /// <summary>
    /// What a page says when the server would not answer. A refusal for who is asking is put in the
    /// page's words: the server's say which rule refused, which is nothing the reader can act on.
    /// </summary>
    public static string Failure(Exception exception) =>
        exception is ScryPermissionException
            ? "You do not have access to this."
            : exception.Message;

    /// <summary>What the board calls each of its stages. The archive is a place, the rest are states.</summary>
    public static string Stage(Stage stage) =>
        stage == Client.Stage.Archived ? "Archive" : stage.ToString();

    /// <summary>One of the model's enums as words: ThirdParty reads "Third party".</summary>
    public static string Words<T>(T value)
        where T : struct, Enum =>
        string.Concat(value.ToString().Select((ch, index) => index > 0 && char.IsUpper(ch) ? $" {char.ToLowerInvariant(ch)}" : ch.ToString()));
}
