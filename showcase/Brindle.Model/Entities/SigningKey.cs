namespace Brindle.Model;

/// <summary>
/// One of the keys a sign-in is protected with. They are kept in the database so that every node
/// reads the cookie any node wrote: a key kept on a node's own disk is one only that node has.
/// </summary>
/// <remarks>
/// Not part of the contract. It carries no Scry attribute, so no query can name it, and the server's
/// description of the model does not mention it.
/// </remarks>
public sealed class SigningKey
{
    public int Id { get; set; }

    [StringLength(200)]
    public string Name { get; set; } = "";

    /// <summary>The key, as ASP.NET Core's Data Protection wrote it.</summary>
    public string Xml { get; set; } = "";
}
