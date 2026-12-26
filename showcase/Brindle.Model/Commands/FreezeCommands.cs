namespace Brindle.Model;

/// <summary>
/// Starts the month-end freeze: finance closes the books, and until it ends nothing that moves
/// money or a claim's standing is taken.
/// </summary>
[Command]
public class StartFreeze
{
    [StringLength(120, MinimumLength = 5)]
    public string Reason { get; set; } = "";
}

/// <summary>Ends the freeze. The one command about the freeze that the freeze must not stop.</summary>
// begin-snippet: brindleEndFreeze
[Command(WhileReadOnly = true)]
public class EndFreeze;
// end-snippet
