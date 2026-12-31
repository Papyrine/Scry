namespace Sample.WebClient;

/// <summary>An employee's status, as the sample writes it for a person to read.</summary>
public static class Statuses
{
    public static string Text(Status value) =>
        value switch
        {
            Status.FullTime => "Full-time",
            Status.PartTime => "Part-time",
            _ => "Contractor"
        };
}
