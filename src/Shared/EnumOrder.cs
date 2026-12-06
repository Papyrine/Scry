// Linked into Scry.Server and Scry.Describe, so the server's description of an enum and the one written
// at build time from the model's metadata order its values by one rule.

using System.Globalization;

/// <summary>
/// The order an enum's values are described in: by value read as unsigned, as <c>Enum.GetNames</c>
/// orders them, so a negative value comes after every other, then by name. The second key is needed
/// because <c>Enum.GetNames</c> leaves members that share a value in no fixed order (past sixteen
/// members its sort is not stable), and metadata reads them in declaration order.
/// </summary>
static class EnumOrder
{
    public static List<(string Name, string Value)> Of(IEnumerable<string> names, IEnumerable<string> values) =>
        names
            .Zip(values, (name, value) => (Name: name, Value: value))
            .OrderBy(_ => Unsigned(_.Value))
            .ThenBy(_ => _.Name, StringComparer.Ordinal)
            .ToList();

    // A constant's bits read as an unsigned number. A negative one is sign-extended to 64 bits, which
    // keeps its place among its enum's values whatever the enum's width.
    static ulong Unsigned(string constant) =>
        constant.StartsWith('-')
            ? unchecked((ulong) long.Parse(constant, CultureInfo.InvariantCulture))
            : ulong.Parse(constant, CultureInfo.InvariantCulture);
}
