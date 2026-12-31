/// <summary>
/// The catastrophe declarations a claim can be tagged with. In production this is an industry feed
/// read over HTTP and held in memory; here it is the same shape with the rows written out. It has no
/// table, which is why the model marks it <c>[QueryablePoco]</c> and the server hands Scry its rows.
/// </summary>
static class CatastropheFeed
{
    public static IReadOnlyList<CatastropheEvent> Events { get; } =
    [
        new()
        {
            Code = "CAT-2605",
            Name = "Storm Odalys",
            LossType = LossType.Storm,
            DeclaredOn = new(2026, 5, 14),
            RegionCode = "NTH"
        },
        new()
        {
            Code = "CAT-2603",
            Name = "Severn valley flooding",
            LossType = LossType.Water,
            DeclaredOn = new(2026, 3, 3),
            RegionCode = "WST"
        },
        new()
        {
            Code = "CAT-2511",
            Name = "Autumn hailstorms",
            LossType = LossType.Storm,
            DeclaredOn = new(2025, 11, 22),
            RegionCode = "MID"
        },
        new()
        {
            Code = "CAT-2508",
            Name = "Storm Ferdia",
            LossType = LossType.Storm,
            DeclaredOn = new(2025, 8, 8),
            RegionCode = "STH"
        }
    ];
}
