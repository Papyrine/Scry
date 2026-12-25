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
            Code = "CAT-2611",
            Name = "Storm Odalys",
            LossType = LossType.Storm,
            DeclaredOn = new(2026, 11, 14),
            RegionCode = "NTH"
        },
        new()
        {
            Code = "CAT-2609",
            Name = "Severn valley flooding",
            LossType = LossType.Water,
            DeclaredOn = new(2026, 9, 3),
            RegionCode = "WST"
        },
        new()
        {
            Code = "CAT-2605",
            Name = "Spring hailstorms",
            LossType = LossType.Storm,
            DeclaredOn = new(2026, 5, 22),
            RegionCode = "MID"
        },
        new()
        {
            Code = "CAT-2602",
            Name = "Storm Ferdia",
            LossType = LossType.Storm,
            DeclaredOn = new(2026, 2, 8),
            RegionCode = "STH"
        }
    ];
}
