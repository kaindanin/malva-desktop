using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class LyraelChatWindow : Form
{
    const int MaxPortrait=165000;
    readonly Action<Icon> setShortcutIcon;
    const string PortraitPath="/v1/lyrael/portrait";
    const string InstallerDocs="https://developer.microsoft.com/microsoft-edge/webview2/";
    static bool loaderSet;
    readonly Uri server;
    readonly string profileRoot;
    readonly Action<Icon> setIcon;
    readonly Action<string> runLocal;
    readonly Action<WindowPlacement> savePlacement;
    readonly WebView2 web;
    readonly Label status;
    readonly Timer iconTimer;
    Icon portrait;
    byte[] portraitBytes;
    string requestId;
    bool initialized, wantChat, permanent, canSave, chatLoaded;
    WindowPlacement placement;

    internal LyraelChatWindow(Uri origin,string profileRoot,Action<Icon> onIcon,Action<string> onLocal,
                              WindowPlacement starting=null,Action<WindowPlacement> store=null,int pollingMs=30000,Action<Icon> setShortcutIcon=null)
    {
        server=origin;this.profileRoot=profileRoot;setIcon=onIcon;runLocal=onLocal;savePlacement=store??(value=>value.Save());
        this.setShortcutIcon=setShortcutIcon??(_=>{});
        Text="Malva";
        Icon=SystemIcons.Application;
        StartPosition=FormStartPosition.Manual;
        MinimumSize=new Size(400,300);
        var screens=Screen.AllScreens.Select(x=>x.WorkingArea).ToArray();
        var primary=Screen.PrimaryScreen.WorkingArea;
        placement=starting??WindowPlacement.Read()??new WindowPlacement(new Rectangle(primary.X+(primary.Width-1100)/2,primary.Y+(primary.Height-760)/2,1100,760),false);
        Bounds=WindowPlacement.Fit(placement.Normal,screens,primary);
        if(placement.Maximized)WindowState=FormWindowState.Maximized;
        web=new WebView2{Dock=DockStyle.Fill,Visible=false,AllowExternalDrop=false};
        status=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,Text="Cargando Malva…",Padding=new Padding(28)};
        Controls.Add(web);
        Controls.Add(status);
        Resize+=delegate{Remember();};
        Move+=delegate{Remember();};
        FormClosing+=delegate(object sender,FormClosingEventArgs e){
            SavePosition();
            if(!permanent && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}
        };
        iconTimer=new Timer{Interval=pollingMs};
        iconTimer.Tick+=async delegate{await RefreshPortrait();};
    }

    internal void Present()
    {
        wantChat=true;
        if(!Visible){
            canSave=false;
            if(placement.Maximized)WindowState=FormWindowState.Maximized;
            Show();
            canSave=true;
        }
        if(WindowState==FormWindowState.Minimized)WindowState=placement.Maximized?FormWindowState.Maximized:FormWindowState.Normal;
        Activate();
        if(initialized && SameOrigin(web.Source) && web.Source.AbsolutePath=="/health")OpenChat();
        else if(initialized)BeginPortraitRefresh();
    }

    internal async Task Initialize()
    {
        try {
            var handle=Handle;
            if(!loaderSet){CoreWebView2Environment.SetLoaderDllFolderPath(EmbeddedBrowser.LoaderPath(profileRoot));loaderSet=true;}
            var options=new CoreWebView2EnvironmentOptions();
            options.AreBrowserExtensionsEnabled=false;
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(profileRoot,"WebView2"),options);
            if(permanent)return;
            await web.EnsureCoreWebView2Async(env);
            if(permanent)return;
            var core=web.CoreWebView2;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=true;
            core.NavigationStarting+=OnNavigation;
            core.NewWindowRequested+=OnNewWindow;
            core.LaunchingExternalUriScheme+=delegate(object s,CoreWebView2LaunchingExternalUriSchemeEventArgs e){
                e.Cancel=true;
                if(e.IsUserInitiated && SameOrigin(ParseUri(e.InitiatingOrigin)) && LyraelDesktop.AppFor(e.Uri)!=null)runLocal(e.Uri);
            };
            core.NavigationCompleted+=async delegate(object s,CoreWebView2NavigationCompletedEventArgs e){
                if(permanent)return;
                if(e.IsSuccess && wantChat && SameOrigin(web.Source) && web.Source.AbsolutePath=="/health"){
                    OpenChat();return;
                }
                if(e.IsSuccess && wantChat && SameOrigin(web.Source)){status.Hide();web.Show();}
                if(e.IsSuccess)await RefreshPortrait();
            };
            core.WebMessageReceived+=OnPortrait;
            initialized=true;
            iconTimer.Start();
            if(wantChat)OpenChat(); else core.Navigate(new Uri(server,"/health").AbsoluteUri);
        } catch(Exception) {
            if(permanent)return;
            status.Text="No se ha podido abrir el chat incrustado. Comprueba que Microsoft Edge WebView2 Runtime esté instalado.";
            var menu=new ContextMenuStrip();
            menu.Items.Add("Abrir Malva en el navegador",null,delegate{OpenExternal(server);});
            menu.Items.Add("Microsoft Edge WebView2",null,delegate{OpenExternal(new Uri(InstallerDocs));});
            status.ContextMenuStrip=menu;
        }
    }

    void OpenChat()
    {
        if(!initialized || permanent || chatLoaded)return;
        chatLoaded=true;
        status.Hide();
        web.Show();
        web.CoreWebView2.Navigate(server.AbsoluteUri+"?desktop=1");
    }

    static Uri ParseUri(string raw)
    { Uri parsed;return Uri.TryCreate(raw,UriKind.Absolute,out parsed)?parsed:null; }

    bool SameOrigin(Uri uri)
    { return uri!=null && uri.Scheme==server.Scheme && String.Equals(uri.Host,server.Host,StringComparison.OrdinalIgnoreCase) && uri.Port==server.Port && uri.UserInfo==""; }

    static void OpenExternal(Uri uri)
    {
        if(uri==null || (uri.Scheme!="https" && uri.Scheme!="http") || uri.UserInfo!="")return;
        try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}catch{}
    }

    void OnNavigation(object sender,CoreWebView2NavigationStartingEventArgs e)
    {
        if(SameOrigin(ParseUri(e.Uri)))return;
        e.Cancel=true;
        if(!e.IsUserInitiated || !SameOrigin(web.Source))return;
        if(LyraelDesktop.AppFor(e.Uri)!=null){runLocal(e.Uri);return;}
        OpenExternal(ParseUri(e.Uri));
    }

    void OnNewWindow(object sender,CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled=true;
        if(!e.IsUserInitiated || !SameOrigin(web.Source))return;
        if(LyraelDesktop.AppFor(e.Uri)!=null){runLocal(e.Uri);return;}
        var url=ParseUri(e.Uri);
        if(SameOrigin(url)){web.CoreWebView2.Navigate(url.AbsoluteUri);return;}
        OpenExternal(url);
    }

    async void BeginPortraitRefresh(){await RefreshPortrait();}

    async Task RefreshPortrait()
    {
        if(!initialized || permanent || !SameOrigin(web.Source))return;
        string nonce=Guid.NewGuid().ToString("N");requestId=nonce;
        string script="(async()=>{ const n='"+nonce+"';try{ "+
             "const r=await fetch('"+PortraitPath+"',{credentials:'same-origin',cache:'no-store',redirect:'error'});"+
             "if(r.status===204||r.status===401||r.status===403){chrome.webview.postMessage({id:n,clear:true});return;}"+
             "if(!r.ok||r.headers.get('content-type')!=='image/png')return; const stream=r.body.getReader(); "+
             "let total=0, pieces=[]; for(;;){const part=await stream.read();if(part.done)break;total+=part.value.length;"+
             "if(total>"+MaxPortrait+"){await stream.cancel();return;} pieces.push(String.fromCharCode.apply(null,part.value));} "+
             "let image=btoa(pieces.join('')); chrome.webview.postMessage({id:n,image});}catch{}})();";
        try{await web.CoreWebView2.ExecuteScriptAsync(script);}catch{}
    }

    sealed class Message { public string id {get;set;} public bool clear {get;set;} public string image {get;set;} }

    void OnPortrait(object sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if(permanent || !SameOrigin(ParseUri(e.Source)) || !SameOrigin(web.Source))return;
        try {
            var json=e.WebMessageAsJson;
            if(json.Length>222000)return;
            var msg=new JavaScriptSerializer{MaxJsonLength=222000,RecursionLimit=6}.Deserialize<Message>(json);
            if(msg==null || requestId==null || msg.id!=requestId)return;
            requestId=null;
            if(msg.clear){ApplyIcon(null,null);setShortcutIcon(null);return;}
            if(String.IsNullOrEmpty(msg.image) || msg.image.Length>221000)return;
            byte[] data=Convert.FromBase64String(msg.image);
            if(portraitBytes!=null && data.SequenceEqual(portraitBytes))return;
            var icon=PortraitIcon(data);
            if(icon!=null){ApplyIcon(icon,data);setShortcutIcon(icon);}
        } catch(Exception){}
    }

    void ApplyIcon(Icon updated,byte[] bytes)
    {
        var old=portrait;
        portrait=updated;portraitBytes=bytes;
        Icon=portrait??SystemIcons.Application;
        setIcon(Icon);
        if(old!=null)old.Dispose();
    }

    internal static Icon PortraitIcon(byte[] bytes)
    {
        byte[] prefix={137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,192,0,0,0,192,8,6,0,0,0};
        if(bytes==null || bytes.Length<prefix.Length || bytes.Length>MaxPortrait || !prefix.SequenceEqual(bytes.Take(prefix.Length)))return null;
        try{
            using(var src=new MemoryStream(bytes,false))
            using(var image=Image.FromStream(src,false,true))
            using(var artwork=new Bitmap(64,64,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using(var bmp=new Bitmap(64,64,System.Drawing.Imaging.PixelFormat.Format32bppArgb)){
                using(var gfx=Graphics.FromImage(artwork)){
                    gfx.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    gfx.DrawImage(image,new Rectangle(0,0,64,64));
                }
                using(var gfx=Graphics.FromImage(bmp))
                using(var shape=new System.Drawing.Drawing2D.GraphicsPath())
                using(var ink=new TextureBrush(artwork)){
                    gfx.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    const float diameter=28;
                    const float end=64-diameter;
                    shape.AddArc(0,0,diameter,diameter,180,90);
                    shape.AddArc(end,0,diameter,diameter,270,90);
                    shape.AddArc(end,end,diameter,diameter,0,90);
                    shape.AddArc(0,end,diameter,diameter,90,90);
                    shape.CloseFigure();
                    gfx.FillPath(ink,shape);
                }
                IntPtr handle=bmp.GetHicon();
                try{using(var wrap=Icon.FromHandle(handle))return (Icon)wrap.Clone();}
                finally{DestroyIcon(handle);}
            }
        }catch(ArgumentException){return null;}catch(ExternalException){return null;}
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);

    void Remember()
    {
        if(!Visible || !canSave || WindowState==FormWindowState.Minimized)return;
        Rectangle normal=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
        if(normal.Width<160 || normal.Height<100)normal=placement.Normal;
        placement=new WindowPlacement(normal,WindowState==FormWindowState.Maximized);
    }

    internal void SavePosition(){if(canSave){Remember();savePlacement(placement);}}

    internal void ClosePermanently()
    {
        SavePosition();
        permanent=true;iconTimer.Stop();iconTimer.Dispose();ApplyIcon(null,null);
        Dispose();
    }
}
