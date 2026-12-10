
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal static class ChatNotice
{
    internal const string Action="notifyChatMessage";
    internal const string RateLimitError="chat-notice-rate-limited";
    internal const string UnavailableError="chat-notice-unavailable";
    internal const string Title="Malva";
    internal const string Body="Tienes un mensaje nuevo.";
    internal const int MaxAvatarBytes=16*1024;
    internal const int MaxBridgeJson=(MaxAvatarBytes+2)/3*4+3072;
    static readonly byte[] PngSignature={137,80,78,71,13,10,26,10};
    static readonly Regex InitialsPattern=new Regex(@"\A[\p{L}\p{Nd}]{1,3}\z",RegexOptions.CultureInvariant);
    static readonly Regex Base64Pattern=new Regex(@"\A[A-Za-z0-9+/]+={0,2}\z",RegexOptions.CultureInvariant);

    internal static bool ValidInitials(string initials){return initials!=null && InitialsPattern.IsMatch(initials);}
    internal static bool ValidText(string text,int limit)
    {
        if(String.IsNullOrWhiteSpace(text) || text.Length>limit)return false;
        foreach(char c in text)if(Char.IsControl(c) || c=='\u2028' || c=='\u2029' ||
            (c>='\u202a' && c<='\u202e') || (c>='\u2066' && c<='\u2069'))return false;
        return true;
    }

    internal static bool ReadAvatar(string image,out byte[] bytes)
    {
        bytes=null;
        if(String.IsNullOrEmpty(image) || image.Length>(MaxAvatarBytes+2)/3*4 || image.Length%4!=0 ||
            !Base64Pattern.IsMatch(image))return false;
        try{
            var data=Convert.FromBase64String(image);
            if(!ValidPng(data))return false;
            bytes=data;
            return true;
        }catch(FormatException){return false;}
    }

    static uint UInt(byte[] bytes,int index)
    {return ((uint)bytes[index]<<24)|((uint)bytes[index+1]<<16)|((uint)bytes[index+2]<<8)|bytes[index+3];}

    static uint Crc(byte[] bytes,int start,int length)
    {
        uint crc=0xffffffff;
        for(int i=start;i<start+length;i++){
            crc^=bytes[i];
            for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0xedb88320:crc>>1;
        }
        return ~crc;
    }

    static bool ValidPng(byte[] bytes)
    {
        if(bytes==null || bytes.Length<57 || bytes.Length>MaxAvatarBytes)return false;
        for(int i=0;i<PngSignature.Length;i++)if(bytes[i]!=PngSignature[i])return false;
        int offset=8, idat=0;
        bool header=false;
        while(offset+12<=bytes.Length){
            uint size=UInt(bytes,offset);
            if(size>bytes.Length-offset-12)return false;
            int n=(int)size;
            string marker=Encoding.ASCII.GetString(bytes,offset+4,4);
            var expected=UInt(bytes,offset+8+n);
            if(Crc(bytes,offset+4,n+4)!=expected)return false;
            if(marker=="IHDR"){
                if(header || offset!=8 || n!=13)return false;
                uint width=UInt(bytes,offset+8),height=UInt(bytes,offset+12);
                if(width<1 || height<1 || width>64 || height>64 || bytes[offset+16]!=8 ||
                   (bytes[offset+17]!=2 && bytes[offset+17]!=6) || bytes[offset+18]!=0 ||
                   bytes[offset+19]!=0 || bytes[offset+20]!=0)return false;
                header=true;
            }else if(!header){return false;}
            else if(marker=="IDAT"){
                if(n==0 || ++idat>16)return false;
            }else if(marker=="IEND"){
                return idat>0 && n==0 && offset+12==bytes.Length;
            }else{
                // Allow only the fixed-size color/DPI chunks emitted by canvas encoders. No profiles, text or animation.
                if(idat>0 || !((marker=="sRGB" && n==1) || (marker=="gAMA" && n==4) ||
                              (marker=="cHRM" && n==32) || (marker=="pHYs" && n==9)))return false;
            }
            offset+=n+12;
        }
        return false;
    }

    internal static Bitmap Decode(byte[] png)
    {
        if(png==null)return null;
        try{
            using(var src=new MemoryStream(png,false))
            using(var image=Image.FromStream(src,false,true))
                return new Bitmap(image);
        }catch(ArgumentException){return null;}catch(ExternalException){return null;}
    }

    // A custom desktop-only window never writes the user's photo to Notification Center or disk.
    // Avoid creating it at all on a noninteractive or secure desktop (e.g. the lock screen).
    internal static bool InteractiveDesktop()
    {
        const int ReadObjects=1,UoiName=2;
        IntPtr desktop=OpenInputDesktop(0,false,ReadObjects);
        if(desktop==IntPtr.Zero)return false;
        try{
            uint needed;
            var name=new StringBuilder(128);
            return GetUserObjectInformation(desktop,UoiName,name,(uint)name.Capacity*2,out needed) &&
                name.ToString().Equals("Default",StringComparison.OrdinalIgnoreCase);
        }finally{CloseDesktop(desktop);}
    }

    internal static bool SelfTest()
    {
        const string prefix="{\"kind\":\"malva-desktop\",\"id\":\"chat-qa\",\"action\":\""+Action+"\"";
        var exact=prefix+",\"revision\":\""+new string('b',64)+"\",\"current\":true";
        var valid=DesktopRequest.Read(exact+",\"initials\":\"Ñ1\"}");
        if(valid==null || !valid.CurrentChat || valid.Initials!="Ñ1" || valid.Avatar!=null ||
           DesktopRequest.Read(exact+",\"initials\":\"E S\"}")!=null ||
           DesktopRequest.Read(exact+",\"initials\":\"abcd\"}")!=null ||
           DesktopRequest.Read(exact+",\"name\":\"not permitted\"}")!=null ||
           DesktopRequest.Read(exact+",\"url\":\"https://example.net\"}")!=null ||
           DesktopRequest.Read(exact+",\"body\":\"not permitted\"}")!=null ||
           DesktopRequest.Read(exact+",\"avatar\":\"data:image/png;base64,AAAA\"}")!=null ||
           DesktopRequest.Read(exact.Replace("true","\"true\"")+"}")!=null ||
           DesktopRequest.Read(exact.Replace(",\"current\":true","")+"}")!=null)return false;
        // A 1x1 PNG of an opaque synthetic pixel, without external assets.
        const string pixel="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC";
        var notice=DesktopRequest.Read(exact+",\"preview\":{\"chat\":\"Grupo de ensayo\",\"sender\":\"Cuenta de ensayo\",\"text\":\"Texto de prueba\"}}");
        if(notice==null || notice.ChatTitle!="Grupo de ensayo" || notice.Sender!="Cuenta de ensayo" ||
           notice.Preview!="Texto de prueba" || ValidText("uno\ntres",170) || ValidText(new string('x',171),170) ||
           ValidText("xx\u202e",170))return false;
        var avatar=DesktopRequest.Read(exact+",\"avatar\":\""+pixel+"\"}");
        if(avatar==null || avatar.Avatar==null)return false;
        using(var picture=Decode(avatar.Avatar))
            if(picture==null || picture.Width!=1 || picture.Height!=1)return false;
        byte[] rejected;
        if(ReadAvatar(new string('a',MaxAvatarBytes*2),out rejected) ||
           ReadAvatar(pixel.Substring(0,pixel.Length-4)+"AAAA",out rejected))return false;
        var gate=new MemoryVoteNotice(TimeSpan.FromSeconds(8));
        var now=TimeSpan.FromSeconds(100);
        gate.Shown(valid.Revision,now);
        string extra=new string('d',64);
        return gate.Decide(valid.Revision,now+TimeSpan.FromSeconds(30))==MemoryVoteDecision.Duplicate &&
               gate.Decide(extra,now+TimeSpan.FromSeconds(7))==MemoryVoteDecision.RateLimited &&
               gate.Decide(extra,now+TimeSpan.FromSeconds(8))==MemoryVoteDecision.Show;
    }

    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr OpenInputDesktop(uint flags,bool inherit,int desiredAccess);
    [DllImport("user32.dll",SetLastError=true)] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder buffer,uint length,out uint needed);
}

internal sealed class ChatNoticePopup : Form
{
    const int NoActivate=0x08000000, ToolWindow=0x80, LayeredWindow=0x80000;
    readonly Timer expiry;
    readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    readonly TrayPalette palette;
    readonly Bitmap avatar;
    readonly string initials,heading,speaker,text;
    readonly Action open;
    bool layered=true;

    internal ChatNoticePopup(byte[] png,string letters,TrayPalette palette,Action open,
                             string heading=null,string speaker=null,string text=null)
    {
        this.palette=palette;avatar=ChatNotice.Decode(png);initials=letters;this.open=open;
        this.heading=heading??ChatNotice.Title;this.speaker=speaker;this.text=text??ChatNotice.Body;
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;Cursor=Cursors.Hand;BackColor=palette.Background;
        AccessibleName=this.heading+(speaker==null?"":" · "+speaker);
        AccessibleDescription=this.text;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
        expiry=new Timer{Interval=250};
        expiry.Tick+=delegate{
            if(clock.Elapsed>=TimeSpan.FromSeconds(speaker==null?7:9) || !ChatNotice.InteractiveDesktop())Close();
        };
    }

    protected override bool ShowWithoutActivation{get{return true;}}

    protected override CreateParams CreateParams{
        get{var p=base.CreateParams;p.ExStyle|=NoActivate|ToolWindow|LayeredWindow;return p;}
    }

    internal void Present()
    {
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        int margin=LogicalToDeviceUnits(16);
        Width=Math.Min(LogicalToDeviceUnits(382),area.Width-2*margin);
        Height=LogicalToDeviceUnits(speaker==null?86:107);
        Location=new Point(area.Right-Width-margin,area.Bottom-Height-margin);
        IntPtr window=Handle;
        const uint NoActivation=0x10, ShowWindow=0x40;
        if(!SetWindowPos(window,new IntPtr(-1),Left,Top,Width,Height,NoActivation|ShowWindow) || !DrawLayer())
            throw new InvalidOperationException("The private desktop notice could not be shown.");
        expiry.Start();
    }

    [DllImport("user32.dll",SetLastError=true)]
    static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    protected override void WndProc(ref Message message)
    {
        if(message.Msg==0x21){message.Result=new IntPtr(3);return;} // WM_MOUSEACTIVATE / MA_NOACTIVATE
        base.WndProc(ref message);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if(layered && DrawLayer())return;
        using(var image=Snapshot())e.Graphics.DrawImageUnscaled(image,0,0);
    }

    bool DrawLayer()
    {
        if(!layered || !IsHandleCreated || Width<40 || Height<40)return false;
        using(var image=Snapshot())layered=TrayLayer.Present(Handle,image);
        if(!layered)TrayLayer.UseOpaqueFallback(Handle);
        return layered;
    }

    internal Bitmap Snapshot()
    {
        var result=new Bitmap(Width,Height,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(result)){
            g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;g.PixelOffsetMode=PixelOffsetMode.Half;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            int radius=LogicalToDeviceUnits(13);
            using(var edge=Round(new RectangleF(0,0,Width,Height),radius))
            using(var inner=Round(new RectangleF(1,1,Width-2,Height-2),radius-1))
            using(var border=new SolidBrush(palette.Border))
            using(var background=new SolidBrush(palette.Background)){
                g.FillPath(border,edge);g.FillPath(background,inner);
            }
            int size=LogicalToDeviceUnits(42),left=LogicalToDeviceUnits(14);
            var spot=new Rectangle(left,(Height-size)/2,size,size);
            if(avatar!=null){
                using(var scaled=new Bitmap(size,size,PixelFormat.Format32bppPArgb)){
                    using(var sample=Graphics.FromImage(scaled)){
                        sample.InterpolationMode=InterpolationMode.HighQualityBicubic;
                        int d=Math.Min(avatar.Width,avatar.Height);
                        using(var wrap=new ImageAttributes()){
                            wrap.SetWrapMode(WrapMode.TileFlipXY);
                            sample.DrawImage(avatar,new Rectangle(0,0,size,size),(avatar.Width-d)/2,(avatar.Height-d)/2,d,d,GraphicsUnit.Pixel,wrap);
                        }
                    }
                    using(var ink=new TextureBrush(scaled,WrapMode.Clamp)){
                        ink.TranslateTransform(spot.Left,spot.Top);
                        g.FillEllipse(ink,spot);
                    }
                }
            }else{
                using(var ink=new SolidBrush(palette.Hover))g.FillEllipse(ink,spot);
                using(var color=new SolidBrush(palette.Foreground))
                using(var basis=SystemFonts.MessageBoxFont)
                using(var font=new Font(basis.FontFamily,LogicalToDeviceUnits(13),FontStyle.Bold,GraphicsUnit.Pixel))
                using(var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                    g.DrawString(initials??"M",font,color,spot,center);
            }
            int x=spot.Right+LogicalToDeviceUnits(12), top=LogicalToDeviceUnits(12);
            using(var color=new SolidBrush(palette.Foreground))
            using(var basis=SystemFonts.MessageBoxFont)
            using(var title=new Font(basis.FontFamily,LogicalToDeviceUnits(14),FontStyle.Bold,GraphicsUnit.Pixel))
            using(var body=new Font(basis.FontFamily,LogicalToDeviceUnits(13),FontStyle.Regular,GraphicsUnit.Pixel))
            using(var format=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
            using(var lines=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit}){
                int width=Width-x-left;
                g.DrawString(heading,title,color,new RectangleF(x,top,width,LogicalToDeviceUnits(21)),format);
                if(speaker!=null)
                    g.DrawString(speaker,body,color,new RectangleF(x,top+LogicalToDeviceUnits(20),width,LogicalToDeviceUnits(19)),format);
                g.DrawString(text,body,color,new RectangleF(x,top+LogicalToDeviceUnits(speaker==null?23:42),width,LogicalToDeviceUnits(42)),lines);
            }
        }
        return result;
    }

    static GraphicsPath Round(RectangleF rect,float radius)
    {
        var path=new GraphicsPath();
        float size=Math.Max(2,Math.Min(radius*2,Math.Min(rect.Width,rect.Height)));
        path.AddArc(rect.X,rect.Y,size,size,180,90);
        path.AddArc(rect.Right-size,rect.Y,size,size,270,90);
        path.AddArc(rect.Right-size,rect.Bottom-size,size,size,0,90);
        path.AddArc(rect.X,rect.Bottom-size,size,size,90,90);
        path.CloseFigure();
        return path;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if(e.Button!=MouseButtons.Left)return;
        Close();
        open();
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing){
            if(expiry!=null){expiry.Stop();expiry.Dispose();}
            if(avatar!=null)avatar.Dispose();
        }
        base.Dispose(disposing);
    }
}
