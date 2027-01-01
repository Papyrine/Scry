namespace Brindle.Web.Claims;

/// <summary>
/// What is typed into the forms of a claim's page, and which of them is open. The panels write to it
/// and the page holds it: a refusal can come after the form has closed, and the page then opens it
/// again as it was sent.
/// </summary>
public sealed record Draft
{
    /// <summary>The one form that is open in the actions, by name. Null where none is.</summary>
    public string? Form { get; set; }

    public int Adjuster { get; set; }

    public decimal? Amount { get; set; }

    public string Payee { get; set; } = "";

    public string Reason { get; set; } = "";

    public string Note { get; set; } = "";

    public bool Privileged { get; set; }
}
