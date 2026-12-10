using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class TrayPalette
{
    internal readonly bool Dark;
    internal readonly Color Background,Foreground,Border,Hover;
    internal TrayPalette(bool dark,Color background,Color foreground,Color border,Color hover)
    {Dark=dark;Background=background;Foreground=foreground;Border=border;Hover=hover;}

    internal static TrayPalette Default(bool dark)
    {
        return dark
            ? new TrayPalette(true,Color.FromArgb(18,18,20),Color.FromArgb(237,237,239),Color.FromArgb(39,39,41),Color.FromArgb(24,24,27))
            : new TrayPalette(false,Color.White,Color.FromArgb(9,9,11),Color.FromArgb(235,235,235),Color.FromArgb(244,244,245));
    }
    internal static TrayPalette Fallback()
    {
        try{
            using(var personal=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return Default(personal!=null && Object.Equals(personal.GetValue("AppsUseLightTheme",1),0));
        }catch{return Default(false);}
    }
    internal static bool TryColor(string raw,out Color color)
    {
        color=Color.Empty;
        int rgb;
        if(raw==null || raw.Length!=7 || raw[0]!='#' ||
           !Int32.TryParse(raw.Substring(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out rgb)) return false;
        color=Color.FromArgb(255,(rgb>>16)&255,(rgb>>8)&255,rgb&255);
        return true;
    }
    static string Hex(Color color){return "#"+(color.ToArgb()&0xffffff).ToString("x6",CultureInfo.InvariantCulture);}
    internal string Encode()
    {return String.Join("|",Dark?"dark":"light",Hex(Background),Hex(Foreground),Hex(Border),Hex(Hover));}
    internal static TrayPalette Decode(string value)
    {
        if(value==null)return null;
        var parts=value.Split('|');
        Color bg,fg,border,hover;
        if(parts.Length!=5 || (parts[0]!="dark" && parts[0]!="light") ||
           !TryColor(parts[1],out bg) || !TryColor(parts[2],out fg) || !TryColor(parts[3],out border) || !TryColor(parts[4],out hover)) return null;
        return new TrayPalette(parts[0]=="dark",bg,fg,border,hover);
    }
}

internal sealed class DesktopTrayMenu : ContextMenuStrip
{
    readonly ToolStripMenuItem exit;
    TrayPalette palette;
    internal TrayPalette Palette{get{return SystemInformation.HighContrast
        ? new TrayPalette(false,SystemColors.Menu,SystemColors.MenuText,SystemColors.WindowFrame,SystemColors.Highlight)
        : palette??TrayPalette.Fallback();}}
    internal int OuterRadius{get{return Math.Max(6,LogicalToDeviceUnits(11));}}

    internal DesktopTrayMenu(Action onExit)
    {
        ShowImageMargin=false;ShowCheckMargin=false;DropShadowEnabled=true;
        Padding=new Padding(5);
        AccessibleName="Menú de Malva";
        exit=new ToolStripMenuItem("Salir"){DisplayStyle=ToolStripItemDisplayStyle.Text,
            Padding=new Padding(10,4,10,4),AutoSize=false,Size=new Size(128,31),AccessibleName="Salir"};
        exit.Click+=delegate{onExit();};
        Items.Add(exit);
        Renderer=new RoundedTrayRenderer(this);
        Opening+=delegate {
            int inset=LogicalToDeviceUnits(5);
            Padding=new Padding(inset);
            exit.Size=new Size(LogicalToDeviceUnits(128),LogicalToDeviceUnits(32));
            exit.Padding=new Padding(LogicalToDeviceUnits(10),LogicalToDeviceUnits(4),
                                     LogicalToDeviceUnits(10),LogicalToDeviceUnits(4));
            Reclip();
        };
    }

    internal void UsePalette(TrayPalette value){palette=value;Invalidate(true);}
    protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);Reclip();}
    protected override void Dispose(bool disposing)
    {
        if(disposing && Region!=null){var prior=Region;Region=null;prior.Dispose();}
        base.Dispose(disposing);
    }
    void Reclip()
    {
        if(Width<4 || Height<4)return;
        var prior=Region;
        using(var path=Round(new RectangleF(0,0,Width,Height),OuterRadius))Region=new Region(path);
        if(prior!=null)prior.Dispose();
    }

    internal static GraphicsPath Round(RectangleF rect,float radius)
    {
        var path=new GraphicsPath();
        float size=Math.Min(radius*2,Math.Min(rect.Width,rect.Height));
        path.AddArc(rect.X,rect.Y,size,size,180,90);
        path.AddArc(rect.Right-size,rect.Y,size,size,270,90);
        path.AddArc(rect.Right-size,rect.Bottom-size,size,size,0,90);
        path.AddArc(rect.X,rect.Bottom-size,size,size,90,90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class RoundedTrayRenderer : ToolStripRenderer
{
    readonly DesktopTrayMenu owner;
    internal RoundedTrayRenderer(DesktopTrayMenu menu){owner=menu;}
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(owner.Palette.Background);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if(owner.Width<4 || owner.Height<4)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var border=new Pen(owner.Palette.Border))
        using(var shape=DesktopTrayMenu.Round(new RectangleF(0.5f,0.5f,owner.Width-1,owner.Height-1),owner.OuterRadius))
            e.Graphics.DrawPath(border,shape);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if(!e.Item.Selected && !e.Item.Pressed)return;
        if(e.Item.Width<4 || e.Item.Height<4)return;
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var brush=new SolidBrush(owner.Palette.Hover))
        using(var shape=DesktopTrayMenu.Round(new RectangleF(1,1,e.Item.Width-2,e.Item.Height-2),Math.Max(4,owner.OuterRadius-4)))
            e.Graphics.FillPath(brush,shape);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor=SystemInformation.HighContrast && (e.Item.Selected || e.Item.Pressed)?SystemColors.HighlightText:owner.Palette.Foreground;
        base.OnRenderItemText(e);
    }
}
