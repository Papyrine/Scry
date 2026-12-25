using Scry.Generated;

namespace Brindle.Client;

/// <summary>A claim as the workboard lists it.</summary>
public sealed record WorkboardRow(
    int Id,
    string Number,
    string Summary,
    LossType LossType,
    ClaimStatus Status,
    string? Customer,
    string? Adjuster,
    string Region,
    DateTimeOffset LodgedAt,
    DateTimeOffset? DueAt,
    decimal? ClaimedAmount);

/// <summary>
/// The queries the workboard makes. Written here, once, and not in a page: the staff app, the ops
/// tool and the tests then ask the same question, and the list of what Brindle asks a server is one
/// that can be read, replayed against a new version of the contract, and measured.
/// </summary>
public static class WorkboardQueries
{
    /// <summary>
    /// The claims still being worked, soonest due first. Whose claims they are is not said here: the
    /// server narrows every query to what the caller may read before any of this is applied.
    /// </summary>
    // begin-snippet: brindleOpenClaims
    public static IQueryable<WorkboardRow> OpenClaims(this ScryQuery query) =>
        query
            .Claim
            .Where(_ => _.Status == ClaimStatus.Lodged || _.Status == ClaimStatus.Assessing || _.Status == ClaimStatus.Approved)
            .OrderBy(_ => _.DueAt)
            .ThenBy(_ => _.Id)
            .Select(_ => new WorkboardRow(
                _.Id,
                _.Number,
                _.Summary,
                _.LossType,
                _.Status,
                _.Policy!.Policyholder!.Name,
                _.Adjuster!.Name,
                _.Region!.Name,
                _.LodgedAt,
                _.DueAt,
                _.ClaimedAmount));
    // end-snippet
}
