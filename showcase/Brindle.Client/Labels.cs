using Scry;
using Scry.Generated;

namespace Brindle.Client;

/// <summary>
/// What slow work is called while it is listed as pending, in every front end that lists it. Made
/// from the command sent, or for work sent from somewhere else from what the server kept of it.
/// </summary>
public static class Labels
{
    // begin-snippet: brindleLabels
    public static ScryCommandLabels AddBrindle(this ScryCommandLabels labels) =>
        labels
            .Add<IssuePayment>(_ => $"Send payment {_.Id} to the bank")
            .Add<ScreenClaim>(_ => $"Screen claim {_.Id} for fraud")
            .Add<ReassignClaims>(_ => "Move an adjuster's claims");
    // end-snippet
}
