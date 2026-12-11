#if WOODEN_INTERFACE
using System.Drawing;
using System.Windows.Forms;

namespace TFMChatLogger.App;

internal sealed class WoodenTrayStyle : ToolStripProfessionalRenderer
{
    private static readonly Color Surface = Color.FromArgb(73, 56, 45);
    private static readonly Color Edge = Color.FromArgb(113, 90, 73);
    private static readonly Color Text = Color.FromArgb(240, 227, 209);
    private static readonly Color Muted = Color.FromArgb(209, 189, 167);
    private static readonly Color Selected = Color.FromArgb(98, 75, 58);

    private WoodenTrayStyle() : base(new MenuColors()) => RoundedEdges = false;

    internal static void Apply(ContextMenuStrip menu)
    {
        menu.BackColor = Surface;
        menu.ForeColor = Text;
        menu.Renderer = new WoodenTrayStyle();
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (SystemInformation.HighContrast) base.OnRenderItemText(e);
        else TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle,
            e.Item.Enabled ? Text : Muted, e.TextFormat);
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => Edge;
        public override Color MenuItemBorder => Edge;
        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
    }
}
#endif
