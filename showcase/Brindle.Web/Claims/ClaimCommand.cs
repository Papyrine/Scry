namespace Brindle.Web.Claims;

/// <summary>A command one panel of a claim's page asks the page to send, and to show the answer to.</summary>
/// <param name="Name">What is being sent, which is what turns every button on the page off until it is answered.</param>
/// <param name="Send">Sends it.</param>
/// <param name="Pending">What to say where it was accepted and is still under way, in place of the usual words.</param>
public sealed record ClaimCommand(string Name, Func<Task<ScryCommandOutcome>> Send, string? Pending = null);
