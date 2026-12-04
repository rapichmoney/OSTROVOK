using Forms=System.Windows.Forms;
using Color=System.Drawing.Color;

namespace DesktopIsland;

internal sealed class TrayPalette:Forms.ProfessionalColorTable
{
    private readonly Color background,border,hover;
    internal TrayPalette(Dictionary<string,System.Windows.Media.Color> colors)
    {
        Color Pick(string key){var c=colors[key];return Color.FromArgb(c.R,c.G,c.B);}
        background=Pick("PopupSurface");border=Pick("PopupBorder");hover=Pick("HoverSurface");UseSystemColors=false;
    }
    public override Color ToolStripDropDownBackground=>background;
    public override Color MenuBorder=>border;
    public override Color MenuItemBorder=>border;
    public override Color MenuItemSelected=>hover;
    public override Color MenuItemSelectedGradientBegin=>hover;
    public override Color MenuItemSelectedGradientEnd=>hover;
    public override Color ImageMarginGradientBegin=>background;
    public override Color ImageMarginGradientMiddle=>background;
    public override Color ImageMarginGradientEnd=>background;
    public override Color SeparatorDark=>border;
    public override Color SeparatorLight=>border;
}
