using Scry.Generated;
using Scry.Linq;

namespace Brindle.Client;

/// <summary>Someone a claim can be given to.</summary>
public sealed record AdjusterRow(int Id, string Name, string Region);

/// <summary>The queries behind the forms that change something: who can be chosen in them.</summary>
public static class DeskQueries
{
    /// <summary>The adjusters who are working, by name.</summary>
    public static IQueryable<AdjusterRow> Adjusters(this ScryQuery query) =>
        query
            .StaffMember
            .Where(_ => _.Role == StaffRole.Adjuster && _.Active)
            .OrderBy(_ => _.Name)
            .Select(_ => new AdjusterRow(_.Id, _.Name, _.Region!.Name));

    public static async Task<IReadOnlyList<AdjusterRow>> ReadAdjusters(this ScryQuery query, Cancel cancel = default)
    {
        using (Purpose.Of("Actions"))
        {
            return await query.Adjusters().ToListAsync(cancel);
        }
    }
}
