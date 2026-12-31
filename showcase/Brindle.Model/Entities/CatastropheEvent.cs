namespace Brindle.Model;

/// <summary>
/// A declared catastrophe: a storm or a flood that will bring claims in bulk. It comes from an
/// industry feed rather than a table, so the server supplies the rows.
/// </summary>
[QueryablePoco]
public class CatastropheEvent
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public LossType LossType { get; set; }
    public DateOnly DeclaredOn { get; set; }
    public string RegionCode { get; set; } = "";
}
