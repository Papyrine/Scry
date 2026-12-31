namespace Brindle.Model;

/// <summary>
/// How long Brindle promises a stage of a claim will take. New in the second contract. It has no
/// table: the days are the desk's own rule, which the server holds and hands to Scry as rows.
/// </summary>
[QueryablePoco]
public class ServicePromise
{
    public ClaimStatus Stage { get; set; }
    public int Days { get; set; }
}
