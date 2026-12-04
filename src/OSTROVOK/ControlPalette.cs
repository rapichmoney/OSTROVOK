using System.Windows.Media;

namespace DesktopIsland;

internal static class ControlPalette
{
    internal static Color Mix(Color a,Color b,double amount)=>Color.FromRgb((byte)(a.R*(1-amount)+b.R*amount),(byte)(a.G*(1-amount)+b.G*amount),(byte)(a.B*(1-amount)+b.B*amount));
    internal static Dictionary<string,Color> Colors((Color Top,Color Middle,Color Bottom,Color Rim) p)=>new()
    {
        ["ControlSurface"]=Mix(p.Top,p.Bottom,.45),["SelectionSurface"]=Mix(p.Top,System.Windows.Media.Colors.White,.14),
        ["HoverSurface"]=Mix(p.Top,System.Windows.Media.Colors.White,.19),["InputSurface"]=p.Bottom,["SwitchOff"]=Mix(p.Top,p.Bottom,.2),
        ["PopupSurface"]=Mix(p.Top,p.Bottom,.25),["PopupBorder"]=Mix(p.Rim,p.Bottom,.65),["Line"]=Mix(p.Rim,p.Bottom,.65),["Accent"]=Mix(p.Top,System.Windows.Media.Colors.White,.78)
    };
}

public partial class MainWindow
{
    private string trayPaletteKey="";
    private void ApplyControlPalette()
    {
        var palette=CompactMaterialColors();var colors=ControlPalette.Colors(palette);
        foreach(var (key,color) in colors)
        {
            if(!Resources.Contains(key)||Resources[key] is not SolidColorBrush brush||brush.IsFrozen){Resources[key]=new SolidColorBrush(color);continue;}
            if(brush.Color!=color)PolishedMotion.Color(brush,color,320);
        }
        if(tray?.ContextMenuStrip is { } menu&&trayPaletteKey!=palette.ToString())
        {
            trayPaletteKey=palette.ToString();menu.Renderer=new System.Windows.Forms.ToolStripProfessionalRenderer(new TrayPalette(colors));
            menu.ForeColor=System.Drawing.Color.FromArgb(240,241,243);
        }
    }
}
