namespace APIDeskUI.Core.Models;

// Data persistensi posisi, ukuran, dan state Maximized jendela di data/window-state.json
public sealed class WindowStateData
{
    public double Width { get; set; } = 1360;
    public double Height { get; set; } = 860;
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool IsMaximized { get; set; }
}
