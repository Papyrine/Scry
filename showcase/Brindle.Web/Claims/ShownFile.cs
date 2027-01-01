namespace Brindle.Web.Claims;

/// <summary>A photo that has been opened, and the bytes it was sent as.</summary>
public sealed record ShownFile(DocumentRow Document, byte[] Bytes);
