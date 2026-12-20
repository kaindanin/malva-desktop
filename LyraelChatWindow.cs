using System;
using System.Diagnostics;
using System.Collections.Generic;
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
    const string TrayWarmupPath="/gui/manifest.webmanifest";
    const string MemoryVotesPath="/gui/lyrael-relationship";
    const string InstallerDocs="https://developer.microsoft.com/microsoft-edge/webview2/";
    static bool loaderSet;
    readonly Uri server;
    readonly string profileRoot;
    readonly Action<Icon> setIcon;
    readonly Action<string> runLocal;
    readonly Action<string> runClickedLocal;
    readonly string localClickToken=Guid.NewGuid().ToString("N");
    readonly Action<WindowPlacement> savePlacement;
    readonly WebView2 web;
    readonly List<MalvaDetachedWindow> detached=new List<MalvaDetachedWindow>();
    readonly Label status;
    readonly TableLayoutPanel recovery;
    readonly Button retry,compatibilityButton;
    readonly FlowLayoutPanel compatibilityBar;
    readonly bool hasFallback;
    string legacyThemeToken;
    bool modernTheme;
    TrayPalette windowPalette;
    internal bool UsesAppCaption {get;private set;}
    readonly Func<DesktopRequest,Task<DesktopResult>> desktop;
    int bridgeDocument;
    readonly Timer iconTimer;
    Icon portrait;
    byte[] portraitBytes;
    string requestId;
    bool initialized, wantChat, wantMemoryVotes, permanent, canSave, chatLoaded;
    WindowPlacement placement;
    bool freshGui=true,preparingGui,networkPolicyEnabled,bypassServiceWorker,bypassHttpCache;
    ulong? freshNavigationId;

    internal LyraelChatWindow(Uri origin,string profileRoot,Action<Icon> onIcon,Action<string> onLocal,
                              WindowPlacement starting=null,Action<WindowPlacement> store=null,int pollingMs=30000,Action<Icon> setShortcutIcon=null,
                              Func<DesktopRequest,Task<DesktopResult>> desktop=null,Action recover=null,Action showDesktopSettings=null,
                              Action<string> onClickedLocal=null)
    {
        server=origin;this.profileRoot=profileRoot;setIcon=onIcon;runLocal=onLocal;runClickedLocal=onClickedLocal;
        savePlacement=store??(value=>value.Save());
        this.setShortcutIcon=setShortcutIcon??(_=>{});this.desktop=desktop;hasFallback=showDesktopSettings!=null;
        Text="Malva";
        portrait=WindowsBrandIcon.ReadCached(profileRoot);
        Icon=portrait??SystemIcons.Application;
        StartPosition=FormStartPosition.Manual;
        MinimumSize=new Size(400,300);
        var screens=Screen.AllScreens.Select(x=>x.WorkingArea).ToArray();
        var primary=Screen.PrimaryScreen.WorkingArea;
        placement=starting??WindowPlacement.Read()??new WindowPlacement(new Rectangle(primary.X+(primary.Width-1100)/2,primary.Y+(primary.Height-760)/2,1100,760),false);
        Bounds=WindowPlacement.Fit(placement.Normal,screens,primary);
        if(placement.Maximized)WindowState=FormWindowState.Maximized;
        web=new WebView2{Dock=DockStyle.Fill,Visible=false,AllowExternalDrop=false};
        recovery=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(28)};
        recovery.RowStyles.Add(new RowStyle(SizeType.Percent,42));
        recovery.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        recovery.RowStyles.Add(new RowStyle(SizeType.Percent,58));
        status=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.BottomCenter,Text="Cargando Malva.",
            Padding=new Padding(0,0,0,14)};
        retry=new Button{Name="RetryServer",Text="Reintentar",AutoSize=true,Visible=false};
        retry.Click+=delegate{chatLoaded=false;OpenChat();};
        var configuration=new Button{Name="ChangeServer",Text="Cambiar servidor",AutoSize=true,Visible=recover!=null};
        if(recover!=null)configuration.Click+=delegate{recover();};
        var recoveryButtons=new FlowLayoutPanel{Anchor=AnchorStyles.None,AutoSize=true,WrapContents=false};
        recoveryButtons.Controls.AddRange(new Control[]{retry,configuration});
        recovery.Controls.Add(status,0,0);
        recovery.Controls.Add(recoveryButtons,0,1);
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2};
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        compatibilityBar=new FlowLayoutPanel{Name="DesktopCompatibilityBar",Dock=DockStyle.Fill,AutoSize=true,
            FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=new Padding(0),Visible=showDesktopSettings!=null};
        compatibilityButton=new Button{Name="DesktopCompatibilitySettings",Text="Ajustes de escritorio",AutoSize=true,
            Visible=showDesktopSettings!=null,Margin=new Padding(5,3,7,3)};
        if(showDesktopSettings!=null)compatibilityButton.Click+=delegate{showDesktopSettings();};
        compatibilityBar.Controls.Add(compatibilityButton);
        shell.Controls.Add(compatibilityBar,0,0);
        var body=new Panel{Dock=DockStyle.Fill,Margin=new Padding(0)};
        body.Controls.Add(web);
        body.Controls.Add(recovery);
        shell.Controls.Add(body,0,1);
        Controls.Add(shell);
        Resize+=delegate{Remember();};
        Move+=delegate{Remember();};
        FormClosing+=delegate(object sender,FormClosingEventArgs e){
            SavePosition();
            if(!permanent && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}
        };
        iconTimer=new Timer{Interval=pollingMs};
        iconTimer.Tick+=async delegate{await RefreshPortrait();};
    }

    internal void UsePalette(TrayPalette palette)
    {
        windowPalette=palette;
        RefreshWindowChrome();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RefreshWindowChrome();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        RefreshWindowChrome();
    }

    void RefreshWindowChrome()
    {
        if(!IsHandleCreated || IsDisposed)return;
        var palette=windowPalette??TrayPalette.Fallback();
        bool contrast=SystemInformation.HighContrast;
        UsesAppCaption=NativeWindowChrome.Apply(Handle,palette,contrast);
        BackColor=contrast?SystemColors.Window:palette.Background;
        if(status!=null)status.ForeColor=contrast?SystemColors.WindowText:palette.Foreground;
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
        if(initialized && !chatLoaded)OpenChat();
        else if(initialized)BeginPortraitRefresh();
    }

    internal void PresentMemoryVotes()
    {
        wantMemoryVotes=true;
        Present();
        if(!initialized || permanent || !wantMemoryVotes || preparingGui)return;
        wantMemoryVotes=false;
        if(SameOrigin(web.Source) && web.Source.AbsolutePath.TrimEnd('/')==MemoryVotesPath)return;
        web.CoreWebView2.Navigate(MemoryVotesUri().AbsoluteUri);
    }

    Uri MemoryVotesUri(){return new Uri(server,MemoryVotesPath+"?desktop=1");}

    internal bool StartHiddenAfterUpdate{get{return !Visible || WindowState==FormWindowState.Minimized;}}

    internal bool IsForegroundChat()
    {
        if(!initialized || permanent || !Visible || WindowState==FormWindowState.Minimized ||
           !SameOrigin(web.Source) || web.Source.AbsolutePath.TrimEnd('/')!="/gui")return false;
        IntPtr active=GetForegroundWindow();
        return active==Handle || (active!=IntPtr.Zero && GetAncestor(active,2)==Handle);
    }

    internal void PollChatNotices()
    {
        if(!initialized || permanent || !chatLoaded || !DesktopPage(web.Source,ChatNotice.Action))return;
        try{web.CoreWebView2.PostWebMessageAsJson("{\"kind\":\"malva-desktop-chat-poll\"}");}
        catch(InvalidOperationException){}
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle,uint flags);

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
            if(desktop!=null && ManagedVoiceBridge.Supports(server)){
                try{await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    LyraelUpdate.ClickScript(localClickToken,server.GetLeftPart(UriPartial.Authority)));}
                catch(Exception){/* The existing settings update remains available. */}
                if(permanent)return;
            }
            if(runClickedLocal!=null){
                try{await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    LocalActionConsent.ClickScript(localClickToken,server.GetLeftPart(UriPartial.Authority)));}
                catch(Exception){/* Without the trusted click hook, protocol links still require confirmation. */}
                if(permanent)return;
            }
            core.NavigationStarting+=OnNavigation;
            core.NewWindowRequested+=OnNewWindow;
            core.LaunchingExternalUriScheme+=delegate(object s,CoreWebView2LaunchingExternalUriSchemeEventArgs e){
                e.Cancel=true;
                if(e.IsUserInitiated && SameOrigin(ParseUri(e.InitiatingOrigin)) && LyraelDesktop.AppFor(e.Uri)!=null)runLocal(e.Uri);
            };
            core.NavigationCompleted+=async delegate(object s,CoreWebView2NavigationCompletedEventArgs e){
                if(permanent)return;
                if(wantChat && SameOrigin(web.Source) && web.Source.AbsolutePath==TrayWarmupPath){
                    OpenChat();return;
                }
                if(freshNavigationId==e.NavigationId){
                    freshNavigationId=null;
                    if(e.IsSuccess && e.HttpStatusCode<400)freshGui=false;
                    await RestoreGuiFetchPolicy();
                    if(permanent)return;
                }
                if(wantChat && ((!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled) ||
                                e.HttpStatusCode==404 || e.HttpStatusCode>=500)){
                    ShowRecovery("No se pudo conectar al servidor de Malva.",true);return;
                }
                if(e.IsSuccess && wantChat && SameOrigin(web.Source)){recovery.Hide();web.Show();}
                if(e.IsSuccess){
                    if(wantChat)await BeginLegacyPalette();
                    await RefreshPortrait();
                }
            };
            core.WebMessageReceived+=OnPageMessage;
            initialized=true;
            iconTimer.Start();
            if(wantChat)OpenChat(); else core.Navigate(new Uri(server,TrayWarmupPath).AbsoluteUri);
        } catch(Exception) {
            if(permanent)return;
            status.Text="No se ha podido abrir el chat incrustado. Comprueba que Microsoft Edge WebView2 Runtime esté instalado.";
            var menu=new ContextMenuStrip();
            menu.Items.Add("Abrir Malva en el navegador",null,delegate{OpenExternal(server);});
            menu.Items.Add("Microsoft Edge WebView2",null,delegate{OpenExternal(new Uri(InstallerDocs));});
            status.ContextMenuStrip=menu;
        }
    }

    async void OpenChat()
    {
        if(!initialized || permanent || chatLoaded)return;
        chatLoaded=true;preparingGui=true;
        ShowRecovery("Cargando Malva.",false);
        bool failed=false;
        try{
            if(freshGui){
                // The old PWA worker may own /gui/ even after the executable
                // updates. Bypass it and the HTTP cache for this load only,
                // without clearing cookies, storage or the worker registration.
                networkPolicyEnabled=await DevTools("Network.enable","{}");
                if(permanent)return;
                bypassServiceWorker=await FetchPolicy("Network.setBypassServiceWorker", "bypass",true);
                if(permanent)return;
                bypassHttpCache=await FetchPolicy("Network.setCacheDisabled", "cacheDisabled",true);
            }
            if(permanent)return;
            var target=wantMemoryVotes?MemoryVotesUri().AbsoluteUri:server.AbsoluteUri+"?desktop=1";
            wantMemoryVotes=false;
            web.CoreWebView2.Navigate(target);
        }catch(Exception){failed=true;}
        finally{preparingGui=false;}
        if(failed && !permanent){
            await RestoreGuiFetchPolicy();
            if(!permanent)ShowRecovery("No se pudo conectar al servidor de Malva.",true);
        }
    }

    Task<bool> FetchPolicy(string method,string field,bool value)
    {return DevTools(method,"{\""+field+"\":"+(value?"true":"false")+"}");}

    async Task<bool> DevTools(string method,string args)
    {
        try{
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync(method,args);
            return true;
        }catch(Exception){return false;}
    }

    async Task RestoreGuiFetchPolicy()
    {
        if(bypassHttpCache){
            bypassHttpCache=false;
            await FetchPolicy("Network.setCacheDisabled","cacheDisabled",false);
        }
        if(bypassServiceWorker){
            bypassServiceWorker=false;
            await FetchPolicy("Network.setBypassServiceWorker","bypass",false);
        }
        if(networkPolicyEnabled){
            networkPolicyEnabled=false;
            await DevTools("Network.disable","{}");
        }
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
        var target=ParseUri(e.Uri);
        if(SameOrigin(target)){
            if((networkPolicyEnabled || bypassServiceWorker || bypassHttpCache) && wantChat && target.AbsolutePath!=TrayWarmupPath)
                freshNavigationId=e.NavigationId;
            unchecked{++bridgeDocument;}legacyThemeToken=null;modernTheme=false;
            compatibilityBar.Visible=hasFallback;
            return;
        }
        e.Cancel=true;
        if(!e.IsUserInitiated || !SameOrigin(web.Source))return;
        if(LyraelDesktop.AppFor(e.Uri)!=null){runLocal(e.Uri);return;}
        OpenExternal(ParseUri(e.Uri));
    }

    void OnNewWindow(object sender,CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled=true;
        if(!e.IsUserInitiated || !SameOrigin(web.Source))return;
        if(LyraelDesktop.AppFor(e.Uri)!=null){
            var from=e.OriginalSourceFrameInfo;
            if(from!=null && SameOrigin(ParseUri(from.Source)))runLocal(e.Uri);
            return;
        }
        var url=ParseUri(e.Uri);
        if(SameOrigin(url)){
            var title=MalvaDetachedWindow.TitleFor(url);
            if(title!=null){
                var frame=e.OriginalSourceFrameInfo;
                if(frame!=null && !SameOrigin(ParseUri(frame.Source)))return;
                OpenDetached(url,title);
                return;
            }
            // Missing or malformed call handoffs must not fall through to the
            // external browser, which does not own this WebView2 pairing.
            if(MalvaDetachedWindow.IsCallRoute(url))return;
        }
        // A popup must never replace the user's chat.
        OpenExternal(url);
    }

    async void OpenDetached(Uri url,string title)
    {
        if(permanent || detached.Count>=12)return;
        var popup=new MalvaDetachedWindow(title,server,Icon,windowPalette??TrayPalette.Fallback());
        detached.Add(popup);
        popup.FormClosed+=delegate{detached.Remove(popup);};
        popup.Show(); // intentionally ownerless: independent taskbar window/move/minimize
        await popup.Open(web.CoreWebView2.Environment,url);
    }

    async void BeginPortraitRefresh(){await RefreshPortrait();}

    async Task RefreshPortrait()
    {
        if(!initialized || permanent || !SameOrigin(web.Source))return;
        string nonce=Guid.NewGuid().ToString("N");requestId=nonce;
        string script="(async()=>{ const n='"+nonce+"';try{ "+
             "const r=await fetch('"+PortraitPath+"',{credentials:'same-origin',cache:'no-store',redirect:'error'});"+
             "if(r.status===204){chrome.webview.postMessage({id:n,clear:true});return;}"+
             "if(!r.ok||r.headers.get('content-type')!=='image/png')return; const stream=r.body.getReader(); "+
             "let total=0, pieces=[]; for(;;){const part=await stream.read();if(part.done)break;total+=part.value.length;"+
             "if(total>"+MaxPortrait+"){await stream.cancel();return;} pieces.push(String.fromCharCode.apply(null,part.value));} "+
             "let image=btoa(pieces.join('')); chrome.webview.postMessage({id:n,image});}catch{}})();";
        try{await web.CoreWebView2.ExecuteScriptAsync(script);}catch{}
    }

    internal bool DesktopPage(Uri source,string action)
    {
        if(!SameOrigin(source))return false;
        string path=source.AbsolutePath;
        if(path.EndsWith("/",StringComparison.Ordinal))path=path.Substring(0,path.Length-1);
        if(path=="/gui" || path=="/gui/settings")return true;
        if(path=="/gui/lirael" && action=="voiceLink")return true;
        if(action=="getUpdateStatus" && IsUpdatePage(source))return true;
        if(action!="theme" && action!=MemoryVoteNotice.Action && action!=ChatNotice.Action)return false;
        switch(path){
            case "/gui/dashboard":case "/gui/get-started":case "/gui/data-sources":case "/gui/agents":
            case "/gui/logs":case "/gui/our-space":case "/gui/lyrael-relationship":case "/gui/account":return true;
            default:return false;
        }
    }

    internal bool DesktopSenderAllowed(Uri source,string action)
    {
        return DesktopPage(source,"theme") ||
            ((action=="voiceLink" || action=="getUpdateStatus") && DesktopPage(source,action));
    }

    bool IsUpdatePage(Uri source)
    {
        return SameOrigin(source) && ManagedVoiceBridge.Supports(source) &&
            (source.AbsolutePath=="/gui" || source.AbsolutePath.StartsWith("/gui/",StringComparison.Ordinal));
    }

    async void OnPageMessage(object sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        var senderUri=ParseUri(e.Source);
        if(permanent || !SameOrigin(senderUri) || !SameOrigin(web.Source))return;
        if(desktop!=null && IsUpdatePage(senderUri) && IsUpdatePage(web.Source)){
            var updateVersion=LyraelUpdate.ReadClick(e.WebMessageAsJson,localClickToken);
            if(updateVersion!=null){
                int document=bridgeDocument;
                await Task.Yield();
                if(permanent || bridgeDocument!=document || !Visible || WindowState==FormWindowState.Minimized ||
                   !IsUpdatePage(web.Source))return;
                try{
                    var response=await desktop(new DesktopRequest{Id="update-click",Action="installClickedUpdate",Revision=updateVersion});
                    if(!permanent && bridgeDocument==document && IsUpdatePage(web.Source) && response!=null && !response.ok)
                        web.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(
                            new {kind="malva-msi-update-result",error=response.error}));
                }catch{}
                return;
            }
        }
        if(runClickedLocal!=null && senderUri.AbsolutePath.TrimEnd('/')=="/gui"){
            var intent=LocalActionConsent.ReadClick(e.WebMessageAsJson,localClickToken);
            if(intent!=null){
                int document=bridgeDocument;
                await Task.Yield(); // Leave WebView2's callback before showing any native confirmation.
                if(!permanent && bridgeDocument==document && Visible && WindowState!=FormWindowState.Minimized &&
                   SameOrigin(web.Source) && web.Source.AbsolutePath.TrimEnd('/')=="/gui")
                    runClickedLocal(intent);
                return;
            }
        }
        if(desktop!=null){
            var request=DesktopRequest.Read(e.WebMessageAsJson);
            if(request!=null && DesktopSenderAllowed(senderUri,request.Action)){
                int document=bridgeDocument;
                bool legacyPalette=request.Action=="theme" && request.Id.StartsWith(LegacyWebPalette.Prefix,StringComparison.Ordinal);
                // Wait for any queued SPA SourceChanged event, and leave the WebView2 callback before modal dialogs.
                await Task.Yield();
                if(permanent || bridgeDocument!=document)return;
                if(!DesktopPage(web.Source,request.Action) && DesktopPage(web.Source,"theme"))
                    await Task.Delay(60); // The renderer can post just before SourceChanged after history.pushState.
                if(permanent || bridgeDocument!=document || !DesktopPage(web.Source,request.Action))return;
                if(request.Action==LocalActionConsent.SetMode && web.Source.AbsolutePath.TrimEnd('/')!="/gui/settings")return;
                if(request.Action!="get" && request.Action!="getUpdateStatus" && request.Action!="theme" &&
                   request.Action!=MemoryVoteNotice.Action && request.Action!=ChatNotice.Action && !Visible)return;
                if(legacyPalette && (request.Id!=legacyThemeToken || modernTheme))return;
                if(request.Action=="theme"){
                    if(!legacyPalette)modernTheme=true;
                    UsePalette(request.Palette);
                }
                try{
                    if(request.Action=="voiceLink"){
                        if(!ManagedVoiceBridge.Supports(web.Source))return;
                        var serializer=new JavaScriptSerializer();
                        const string sessionCheck="(async()=>{try{const r=await fetch('/account/session',{credentials:'same-origin',cache:'no-store',redirect:'error',signal:AbortSignal.timeout(3000)});return r.ok && typeof (await r.json()).username==='string';}catch{return false;}})()";
                        var session=await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                            serializer.Serialize(new {expression=sessionCheck,awaitPromise=true,returnByValue=true}));
                        var parsed=serializer.DeserializeObject(session) as System.Collections.Generic.Dictionary<string,object>;
                        object raw,allowed;
                        if(parsed==null || !parsed.TryGetValue("result",out raw))return;
                        var value=raw as System.Collections.Generic.Dictionary<string,object>;
                        if(value==null || !value.TryGetValue("value",out allowed) || !Object.Equals(allowed,true) ||
                           permanent || bridgeDocument!=document || !DesktopPage(web.Source,"voiceLink"))return;
                        await RefreshPortrait();
                        var token=await ManagedVoiceBridge.Start();
                        if(permanent || bridgeDocument!=document || !DesktopPage(web.Source,"voiceLink"))return;
                        web.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(
                           new { kind="malva-desktop-result", id=request.Id, ok=token!=null,
                                 voiceToken=token, voicePort=ManagedVoiceBridge.Port }));
                        return;
                    }
                    var response=await desktop(request);
                    if(response==null || permanent || bridgeDocument!=document || !DesktopPage(web.Source,request.Action))return;
                    var result=new System.Collections.Generic.Dictionary<string,object>{
                        {"kind",response.kind},{"id",response.id},{"ok",response.ok}};
                    if(request.Action=="getUpdateStatus" && response.version!=null)result["version"]=response.version;
                    if(request.Action!="theme" && request.Action!="getUpdateStatus" && request.Action!=MemoryVoteNotice.Action &&
                       request.Action!=ChatNotice.Action && response.state!=null)result["state"]=response.state;
                    if(response.error!=null)result["error"]=response.error;
                    if(!legacyPalette)web.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(result));
                    if(request.Action=="get" && response.ok && response.state!=null)compatibilityBar.Hide();
                }catch{}
                return;
            }
        }
        OnPortrait(sender,e);
    }

    async Task BeginLegacyPalette()
    {
        if(desktop==null || modernTheme || legacyThemeToken!=null || !DesktopPage(web.Source,"theme"))return;
        var token=LegacyWebPalette.Prefix+Guid.NewGuid().ToString("N");
        legacyThemeToken=token;
        try{await web.CoreWebView2.ExecuteScriptAsync(LegacyWebPalette.Script(token));}
        catch{}
    }

    void ShowRecovery(string message,bool canRetry)
    {
        web.Hide();
        compatibilityBar.Visible=hasFallback;
        status.Text=message;
        retry.Visible=canRetry;
        recovery.Show();
        recovery.BringToFront();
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

    internal byte[] NoticePortrait(){return portraitBytes;}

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
        permanent=true;
        foreach(var popup in detached.ToArray())popup.Close();
        detached.Clear();
        iconTimer.Stop();iconTimer.Dispose();ApplyIcon(null,null);
        Dispose();
    }
}

internal sealed class MalvaDetachedWindow : Form
{
    readonly Uri origin;
    readonly WebView2 reader;
    readonly Label state;
    readonly Icon mark;
    readonly TrayPalette palette;

    internal MalvaDetachedWindow(string title,Uri origin,Icon icon,TrayPalette palette)
    {
        this.origin=origin;
        this.palette=palette;
        Text=title+" | Malva";
        StartPosition=FormStartPosition.WindowsDefaultLocation;
        MinimumSize=new Size(400,300);
        var area=Screen.PrimaryScreen.WorkingArea;
        Size=new Size(Math.Min(1000,Math.Max(400,area.Width-80)),Math.Min(760,Math.Max(300,area.Height-70)));
        ShowInTaskbar=true;
        mark=icon==null?null:(Icon)icon.Clone();
        if(mark!=null)Icon=mark;
        reader=new WebView2{Dock=DockStyle.Fill,Visible=false,AllowExternalDrop=false};
        state=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,Text="Cargando Malva."};
        Controls.Add(reader);
        Controls.Add(state);
    }

    protected override void OnHandleCreated(EventArgs args)
    {
        base.OnHandleCreated(args);
        NativeWindowChrome.Apply(Handle,palette,SystemInformation.HighContrast);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if(disposing && mark!=null)mark.Dispose();
    }

    const string CallPath="/gui/call-window";

    internal static bool IsCallRoute(Uri target)
    {
        return target!=null && target.IsAbsoluteUri &&
            String.Equals(target.AbsolutePath.TrimEnd('/'),CallPath,StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsCallHandoff(Uri target)
    {
        if(!IsCallRoute(target))return false;
        // Match the literal path, not aliases collapsed by Uri (slash,
        // casing, percent escapes or traversal segments). No query at all.
        var raw=target.OriginalString;
        int authority=raw.IndexOf("://",StringComparison.Ordinal);
        int start=authority<0?-1:raw.IndexOf('/',authority+3);
        if(start<0 || raw.Length-start!=CallPath.Length+33 ||
            string.CompareOrdinal(raw,start,CallPath+"#",0,CallPath.Length+1)!=0)return false;
        for(int i=start+CallPath.Length+1;i<raw.Length;i++){
            char c=raw[i];
            if(!(c>='0' && c<='9') && !(c>='a' && c<='f'))return false;
        }
        return true;
    }

    internal static string TitleFor(Uri target)
    {
        if(IsCallRoute(target))return IsCallHandoff(target)?"Llamada":null;
        switch(target.AbsolutePath.TrimEnd('/')){
            case "/gui/dashboard-section":
                var section=target.Query.TrimStart('?').Split('&').FirstOrDefault(x=>x.StartsWith("section=",StringComparison.Ordinal));
                switch(section){
                    case "section=memory": return "Red neuronal";
                    case "section=tools": return "Herramientas";
                    case "section=workshop": return "Tareas";
                    case "section=tracking": return "Seguimientos";
                    default: return "Panel de control";
                }
            case "/gui/browser-window": return "Navegador";
            case "/gui/lyrael-relationship": return "Relación";
            default: return null;
        }
    }

    bool SameOrigin(string address)
    {
        Uri target;
        return Uri.TryCreate(address,UriKind.Absolute,out target) && target.UserInfo=="" &&
            target.Scheme==origin.Scheme && target.Port==origin.Port &&
            String.Equals(target.Host,origin.Host,StringComparison.OrdinalIgnoreCase);
    }

    internal async Task Open(CoreWebView2Environment environment,Uri url)
    {
        try{
            await reader.EnsureCoreWebView2Async(environment);
            if(IsDisposed)return;
            var core=reader.CoreWebView2;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            // Do not install the main native bridge into background panels.
            core.Settings.IsWebMessageEnabled=false;
            if(IsCallHandoff(url)){
                // Controls only. Listening and speaking stay on the original
                // call session even if this origin had a prior permission.
                core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){
                    e.SavesInProfile=false;
                    e.State=CoreWebView2PermissionState.Deny;
                    e.Handled=true;
                };
            }
            core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                if(!SameOrigin(e.Uri)) e.Cancel=true;
            };
            core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
            core.LaunchingExternalUriScheme+=delegate(object sender,CoreWebView2LaunchingExternalUriSchemeEventArgs e){e.Cancel=true;};
            core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){
                if(IsDisposed)return;
                if(e.IsSuccess && e.HttpStatusCode<400){state.Hide();reader.Show();}
                else {reader.Hide();state.Text="No se pudo abrir esta vista de Malva.";state.Show();}
            };
            core.Navigate(url.AbsoluteUri);
        }catch(Exception){if(!IsDisposed)state.Text="No se pudo abrir esta vista de Malva.";}
    }
}

// Use Windows' real non-client frame. Dragging, keyboard access, hover,
// Snap Layouts, the caption controls and their hit targets remain native.
internal static class NativeWindowChrome
{
    const int DarkMode=20, LegacyDarkMode=19, Border=34, Caption=35, CaptionText=36;
    const uint SystemDefault=0xffffffff;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref uint value,int size);

    static int Set(IntPtr hwnd,int attribute,uint value)
    {return DwmSetWindowAttribute(hwnd,attribute,ref value,sizeof(uint));}

    static uint ColorValue(Color color)
    {return (uint)ColorTranslator.ToWin32(Color.FromArgb(color.R,color.G,color.B));}

    internal static bool Apply(IntPtr hwnd,TrayPalette palette,bool highContrast)
    {
        try{
            uint dark=(!highContrast && palette.Dark)?1u:0u;
            if(Set(hwnd,DarkMode,dark)<0)Set(hwnd,LegacyDarkMode,dark);
            // Exact app colors use the Win11 attributes. On older Windows the
            // calls are safely ignored, leaving its light/dark native frame.
            int caption=Set(hwnd,Caption,highContrast?SystemDefault:ColorValue(palette.Background));
            int text=Set(hwnd,CaptionText,highContrast?SystemDefault:ColorValue(palette.Foreground));
            Set(hwnd,Border,highContrast?SystemDefault:ColorValue(palette.Border));
            return !highContrast && caption==0 && text==0;
        }catch(DllNotFoundException){return false;}catch(EntryPointNotFoundException){return false;}
    }
}
