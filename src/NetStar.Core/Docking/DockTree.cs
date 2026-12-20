using System.Text.Json.Serialization;

namespace NetStar.Core.Docking;

public enum DockSplitOrientation
{
    Horizontal,
    Vertical
}

/// <summary>
/// Cílová pozice při rekurzivním dokování panelu vůči jinému panelu nebo uzlu stromu.
/// </summary>
public enum DockDropPosition
{
    Center,
    Left,
    Right,
    Top,
    Bottom
}

/// <summary>
/// Základní uzel rekurzivního dokovacího stromu (binární split strom s listovými tab skupinami).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(DockSplitNode), "split")]
[JsonDerivedType(typeof(DockLeafNode), "leaf")]
public abstract class DockNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
}

/// <summary>
/// Vnitřní uzel rozdělující prostor vodorovně (vlevo/vpravo) nebo svisle (nahoře/dole).
/// </summary>
public sealed class DockSplitNode : DockNode
{
    public DockSplitOrientation Orientation { get; set; } = DockSplitOrientation.Horizontal;
    public double Ratio { get; set; } = 0.5;
    public DockNode? First { get; set; }
    public DockNode? Second { get; set; }
}

/// <summary>
/// Listový uzel představující skupinu záložek s jedním nebo více panely.
/// </summary>
public sealed class DockLeafNode : DockNode
{
    public List<string> PanelIds { get; set; } = [];
    public string? ActivePanelId { get; set; }
}
