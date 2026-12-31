namespace Brindle.Server;

/// <summary>Someone the sign-in page offers: a seeded identity, and what signing in as them shows.</summary>
public sealed record Persona(string Login, string Kind, string Name, string Title, string Blurb);

/// <summary>
/// The people the app is demonstrated through. Each is a row the seed writes; this is only what the
/// sign-in page says about them.
/// </summary>
public static class Personas
{
    public static IReadOnlyList<Persona> All { get; } =
    [
        new("priya", nameof(CallerKind.Staff), "Priya Nair", "Claims adjuster, North", "Works the North region's claims. Approves up to £5,000 on her own."),
        new("marcus", nameof(CallerKind.Staff), "Marcus Bell", "Supervisor", "Sees every region, and archived claims. Approves up to £50,000."),
        new("dana", nameof(CallerKind.Staff), "Dana Okafor", "Fraud analyst", "Reads every claim's fraud score, and the notes that carry legal advice."),
        new("felix", nameof(CallerKind.Staff), "Felix Hartmann", "Finance", "Issues payments and reads bank details. Starts the month-end freeze."),
        new("olive", nameof(CallerKind.Staff), "Olive Brandt", "Privacy officer", "Answers who has seen a customer's data, and erases it on request."),
        new("sam", nameof(CallerKind.Staff), "Sam Whitlock", "Operations", "Keeps the desk running: reference data, reassignments, the system's health."),
        new("tomas", nameof(CallerKind.Supplier), "Tomas Reyes", "Reyes Roofing", "A repair firm. Sees the jobs sent to it, and nothing else."),
        new("harriet", nameof(CallerKind.Policyholder), "Harriet Lowe", "Policyholder", "A customer. Sees her own policies and claims.")
    ];
}
