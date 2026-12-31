namespace Brindle.Model;

/// <summary>
/// Reading claims that have been archived: closed long enough ago to be off every list.
/// </summary>
/// <remarks>
/// Not a command, since there is nothing to send. A capability is what a screen reads to decide
/// whether to offer the archive at all, and the server decides it again when a query asks to read
/// past the filter that hides those claims. Who has it is the host's to say, so no policy is named here.
/// </remarks>
// begin-snippet: brindleCapability
[Capability]
public class ReadArchive;
// end-snippet
