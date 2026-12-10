using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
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
    const int LayeredWindowStyle=0x80000;
    readonly ExitMenuItem exit;
    TrayPalette palette;
    internal TrayPalette Palette{get{return SystemInformation.HighContrast
        ? new TrayPalette(false,SystemColors.Menu,SystemColors.MenuText,SystemColors.WindowFrame,SystemColors.Highlight)
        : palette??TrayPalette.Fallback();}}

    internal DesktopTrayMenu(Action onExit)
    {
        ShowImageMargin=false;ShowCheckMargin=false;DropShadowEnabled=false;AutoSize=false;
        AccessibleName="Menú de Malva";
        exit=new ExitMenuItem(){DisplayStyle=ToolStripItemDisplayStyle.Text,
            Padding=Padding.Empty,AutoSize=false,TextAlign=ContentAlignment.MiddleCenter,AccessibleName="Salir"};
        exit.Click+=delegate{onExit();};
        Items.Add(exit);
        Renderer=new FallbackTrayRenderer(this);
        ApplyLayout();
    }

    protected override CreateParams CreateParams
    {
        get{var p=base.CreateParams;p.ExStyle|=LayeredWindowStyle;return p;}
    }
    sealed class ExitMenuItem : ToolStripMenuItem
    {
        internal ExitMenuItem():base("Salir"){}
        internal void Place(Rectangle area){if(Bounds!=area)SetBounds(area);}
    }

    Rectangle ExitArea
    {
        get{
            int inset=LogicalToDeviceUnits(6);
            return Rectangle.FromLTRB(inset,inset,Width-inset,Height-inset);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if(exit!=null && ExitArea.Width>0 && ExitArea.Height>0)exit.Place(ExitArea);
    }
    void ApplyLayout()
    {
        int inset=LogicalToDeviceUnits(6);
        Padding=new Padding(inset);
        exit.Size=new Size(LogicalToDeviceUnits(126),LogicalToDeviceUnits(36));
        Size=new Size(exit.Width+2*inset,exit.Height+2*inset);
    }
    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        ApplyLayout();
        PresentedWithAlpha=false;
        base.OnOpening(e);
    }
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        PaintLayer();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(Visible)PaintLayer();
    }

    internal bool PresentedWithAlpha{get;private set;}
    internal void UsePalette(TrayPalette value){palette=value;Invalidate(true);}
    internal Bitmap Snapshot(bool highlighted)
    {
        return Render(Width,Height,ExitArea,LogicalToDeviceUnits(12),LogicalToDeviceUnits(8),
            LogicalToDeviceUnits(13),Palette,highlighted,SystemInformation.HighContrast,exit.Text);
    }

    void PaintLayer()
    {
        if(!IsHandleCreated || Width<4 || Height<4 || exit.Bounds.IsEmpty)return;
        using(var surface=Snapshot(exit.Selected || exit.Pressed))
            PresentedWithAlpha=TrayLayer.Present(Handle,surface);
        if(!PresentedWithAlpha) TrayLayer.UseOpaqueFallback(Handle);
    }

    internal static Bitmap Render(int width,int height,Rectangle item,int radius,int hoverRadius,float fontPixels,
        TrayPalette colors,bool highlighted,bool highContrast,string label)
    {
        var surface=new Bitmap(width,height,PixelFormat.Format32bppPArgb);
        using(var graphics=Graphics.FromImage(surface)){
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode=PixelOffsetMode.Half;
            graphics.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            // Blend from the actual menu colours straight to the desktop, without a white backing colour.
            using(var border=new SolidBrush(colors.Border))
            using(var fill=new SolidBrush(colors.Background))
            using(var outer=Round(new RectangleF(0,0,width,height),radius))
            using(var inner=Round(new RectangleF(1,1,width-2,height-2),Math.Max(1,radius-1))){
                graphics.FillPath(border,outer);
                graphics.FillPath(fill,inner);
            }
            if(highlighted && item.Width>2 && item.Height>2){
                using(var hover=new SolidBrush(colors.Hover))
                using(var shape=Round(item,hoverRadius))
                    graphics.FillPath(hover,shape);
            }
            using(var baseFont=SystemFonts.MessageBoxFont)
            using(var font=new Font(baseFont.FontFamily,fontPixels,FontStyle.Regular,GraphicsUnit.Pixel))
            using(var text=new SolidBrush(highlighted && highContrast?SystemColors.HighlightText:colors.Foreground))
            using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,
                FormatFlags=StringFormatFlags.NoWrap}){
                graphics.DrawString(label,font,text,new RectangleF(0,item.Top,width,item.Height),format);
            }
        }
        return surface;
    }

    static GraphicsPath Round(RectangleF rect,float radius)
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

internal sealed class FallbackTrayRenderer : ToolStripRenderer
{
    readonly DesktopTrayMenu owner;
    internal FallbackTrayRenderer(DesktopTrayMenu menu){owner=menu;}
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(owner.Palette.Background);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using(var pen=new Pen(owner.Palette.Border))
            e.Graphics.DrawRectangle(pen,0,0,owner.Width-1,owner.Height-1);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if(e.Item.Selected || e.Item.Pressed)
            using(var brush=new SolidBrush(owner.Palette.Hover))
                e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var colors=owner.Palette;
        var fg=SystemInformation.HighContrast && (e.Item.Selected || e.Item.Pressed)?SystemColors.HighlightText:colors.Foreground;
        TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,new Rectangle(Point.Empty,e.Item.Size),
            fg,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
    }
}

internal static class TrayLayer
{
    const int ExStyle=-20, LayeredStyle=0x80000;
    [StructLayout(LayoutKind.Sequential)] struct Header
    {
        internal int Size,Width,Height;
        internal ushort Planes,BitDepth;
        internal int Compression,SizeImage,HorizontalResolution,VerticalResolution,ColorsUsed,ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)] struct DrawSize
    {
        internal int Width,Height;
        internal DrawSize(int width,int height){Width=width;Height=height;}
    }
    [StructLayout(LayoutKind.Sequential)] struct DrawPoint{internal int X,Y;}
    [StructLayout(LayoutKind.Sequential)] struct Blend
    {
        internal byte Operation,Flags,Opacity,AlphaFormat;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc,ref Header header,uint usage,out IntPtr bits,IntPtr section,uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll",SetLastError=true)] static extern bool UpdateLayeredWindow(IntPtr window,IntPtr dstDc,IntPtr dst,
        ref DrawSize size,IntPtr srcDc,ref DrawPoint src,int colorKey,ref Blend blend,uint flags);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")] static extern int SetWindowLong(IntPtr window,int index,int value);

    internal static bool Present(IntPtr handle,Bitmap surface)
    {
        if((GetWindowLong(handle,ExStyle)&LayeredStyle)==0)return false;
        int w=surface.Width,h=surface.Height,len=w*h*4;
        var header=new Header{Size=Marshal.SizeOf(typeof(Header)),Width=w,Height=-h,Planes=1,BitDepth=32,SizeImage=len};
        var size=new DrawSize(w,h);
        var origin=new DrawPoint();
        var blend=new Blend{Opacity=255,AlphaFormat=1};
        var dc=CreateCompatibleDC(IntPtr.Zero);
        if(dc==IntPtr.Zero)return false;
        IntPtr dib=IntPtr.Zero,prior=IntPtr.Zero;
        try{
            IntPtr bits;
            dib=CreateDIBSection(dc,ref header,0,out bits,IntPtr.Zero,0);
            if(dib==IntPtr.Zero || bits==IntPtr.Zero)return false;
            var data=surface.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
            try{
                var buffer=new byte[w*4];
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),buffer,0,buffer.Length);
                    Marshal.Copy(buffer,0,IntPtr.Add(bits,y*buffer.Length),buffer.Length);
                }
            }finally{surface.UnlockBits(data);}
            prior=SelectObject(dc,dib);
            if(prior==IntPtr.Zero || prior==new IntPtr(-1))return false;
            return UpdateLayeredWindow(handle,IntPtr.Zero,IntPtr.Zero,ref size,dc,ref origin,0,ref blend,2);
        }finally{
            if(prior!=IntPtr.Zero && prior!=new IntPtr(-1))SelectObject(dc,prior);
            if(dib!=IntPtr.Zero)DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    internal static void UseOpaqueFallback(IntPtr handle)
    {
        var style=GetWindowLong(handle,ExStyle);
        if((style&LayeredStyle)!=0)SetWindowLong(handle,ExStyle,style&~LayeredStyle);
    }
}
