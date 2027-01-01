namespace Brindle.Web.Commands;

public static class Offering
{
    /// <summary>
    /// Whether a command is worth a button. It is where this caller may ever send it. Whether they
    /// may send it against one row is the row's to say, and turns the button on or off. While the
    /// desk is frozen the server refuses everything for one reason, so nothing is hidden and
    /// everything says why.
    /// </summary>
    public static bool Offered(this ScryClient client, string command) =>
        client.Can(command) || client.ReadOnly is not null;
}
