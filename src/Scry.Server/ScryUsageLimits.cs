namespace Scry;

/// <summary>
/// How much a <see cref="IScryUsageStore"/> keeps of each client version, from
/// <see cref="ScryClientUsageOptions"/>. Past one of the three sizes what arrives is left out, and the
/// client is marked incomplete.
/// </summary>
/// <param name="Shapes">The most shapes of one client.</param>
/// <param name="Conditions">The most conditions of one shape.</param>
/// <param name="Size">The most characters of one client's shapes and conditions together.</param>
/// <param name="KeepFrom">
/// The day before which what was last seen is forgotten. Null to forget nothing. What was forgotten does
/// not mark its client incomplete.
/// </param>
public sealed record ScryUsageLimits(int Shapes, int Conditions, int Size, Date? KeepFrom);
