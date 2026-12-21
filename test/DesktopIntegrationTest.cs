using System;
using System.Drawing;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

internal static class DesktopIntegrationTest
{
    static int exitCode=1, mode, seesPortrait, seenGui, ignoredRequests;
    static Color lastIcon;
    static byte[] red,blue;
    static HttpListener fixture;
    static readonly List<string> desktopCalls=new List<string>(), desktopPalettes=new List<string>();
    static readonly ConcurrentQueue<string> desktopResults=new ConcurrentQueue<string>();
    static volatile bool tryWrongRoute,unavailable,legacy;
    static volatile int legacyMode;
    static int servedNewPage,servedFrame,seenRelationship,seenCallWindow;
    static WebView2 Embedded(Control parent)
    {
        foreach(Control item in parent.Controls){
            var web=item as WebView2??Embedded(item);
            if(web!=null)return web;
        }
        return null;
    }

    static async Task ClickDetachedLink(LyraelChatWindow chat,WebView2 web,int y){
            chat.Activate();web.Focus();
            var point="\"button\":\"left\",\"clickCount\":1,\"x\":40,\"y\":"+y;
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","{\"type\":\"mousePressed\","+point+"}");
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","{\"type\":\"mouseReleased\","+point+"}");
        }

    static async Task VerifyDetached(LyraelChatWindow chat,Uri origin)
    {
        var web=Embedded(chat);
        var original=web.Source.AbsoluteUri;
        await web.CoreWebView2.ExecuteScriptAsync(
            "document.body.innerHTML='<a href=\"/gui/dashboard-section?section=memory\" target=\"_blank\" rel=\"noopener\" style=\"position:fixed;left:8px;top:8px;width:160px;height:40px;z-index:9999\">Red</a>"+
            "<a href=\"/gui/browser-window\" target=\"_blank\" rel=\"noopener\" style=\"position:fixed;left:8px;top:56px;width:160px;height:40px;z-index:9999\">Navegador</a>';");
        await ClickDetachedLink(chat,web,20);
        await Require(()=>Application.OpenForms.OfType<MalvaDetachedWindow>().Any(w=>w.Text.StartsWith("Red neuronal")&&Embedded(w).Visible),
            "native WebView2 user click opened a separate top-level network window");
        await ClickDetachedLink(chat,web,70);
        await Require(()=>Application.OpenForms.OfType<MalvaDetachedWindow>().Count(w=>Embedded(w).Visible)==2,
            "browser and network can stay open alongside the original window");
        var windows=Application.OpenForms.OfType<MalvaDetachedWindow>().ToArray();
        if(web.Source.AbsoluteUri!=original || windows.Any(w=>w.Owner!=null||!w.ShowInTaskbar)
            || windows.Select(w=>w.Handle).Distinct().Count()!=2)throw new Exception("Popup replaced the original or was not independent");
        var target=windows.Single(w=>w.Text.StartsWith("Red neuronal"));
        var browser=windows.Single(w=>w.Text.StartsWith("Navegador"));
        if(Embedded(target).Source.AbsolutePath!="/gui/dashboard-section" || Embedded(browser).Source.AbsolutePath!="/gui/browser-window")
            throw new Exception("Detached route not loaded");
        target.Location=new Point(target.Left+18,target.Top+13);
        target.Close();
        if(!browser.Visible || !chat.Visible || web.Source.AbsoluteUri!=original)
            throw new Exception("Closing one detached panel affected the remaining windows");
        const string callRoute="/gui/call-window", pair="0123456789abcdef0123456789abcdef";
        foreach(string invalid in new[]{callRoute,callRoute+"#",callRoute+"#"+pair.Substring(1),
            callRoute+"#"+pair+"0",callRoute+"#"+pair.ToUpperInvariant(),callRoute+"/#"+pair,
            callRoute+"?x=1#"+pair,callRoute+"?#"+pair,"/gui/./call-window#"+pair,
            "/gui/%63all-window#"+pair,"/gui/Call-window#"+pair,callRoute+"#%30"+pair.Substring(1)})
            if(MalvaDetachedWindow.TitleFor(new Uri(origin.GetLeftPart(UriPartial.Authority)+invalid))!=null)
                throw new Exception("Non-allowlisted call handoff");
        var absoluteCall=new Uri(origin,callRoute+"#"+pair);
        if(MalvaDetachedWindow.TitleFor(absoluteCall)!="Llamada")
            throw new Exception("Call handoff rejected");
        await web.CoreWebView2.ExecuteScriptAsync(
            "document.body.innerHTML='<a href=\""+callRoute+"?ignored=1#"+pair+"\" target=\"_blank\" rel=\"noopener\" style=\"position:fixed;left:8px;top:8px;width:160px;height:40px;z-index:9999\">Invalid</a>"+
            "<a href=\""+callRoute+"#"+pair+"\" target=\"_blank\" rel=\"noopener\" style=\"position:fixed;left:8px;top:56px;width:160px;height:40px;z-index:9999\">Llamada</a>';");
        await ClickDetachedLink(chat,web,20);
        await Task.Delay(350);
        if(seenCallWindow!=0 || Application.OpenForms.OfType<MalvaDetachedWindow>().Count()!=1)
            throw new Exception("Invalid call link navigated");
        await ClickDetachedLink(chat,web,70);
        await Require(()=>Application.OpenForms.OfType<MalvaDetachedWindow>().Any(w=>w.Text.StartsWith("Llamada")&&Embedded(w).Visible),
            "valid call opens an independent native controller");
        var callPanel=Application.OpenForms.OfType<MalvaDetachedWindow>().Single(w=>w.Text.StartsWith("Llamada"));
        var callReader=Embedded(callPanel);
        if(callPanel.Owner!=null || !callPanel.ShowInTaskbar || callReader.Source!=absoluteCall ||
            callReader.Source.Fragment!="#"+pair || callReader.CoreWebView2.Settings.IsWebMessageEnabled ||
            callReader.CoreWebView2.Settings.AreHostObjectsAllowed || seenCallWindow!=1)
            throw new Exception("Call window is not detached, paired and unprivileged");
        callPanel.Close();
        if(!browser.Visible || !chat.Visible || web.Source.AbsoluteUri!=original)
            throw new Exception("Closing call controller affected the main view");
    }

    const string BridgeHtml=@"<script>
       const send=(id,action,extra={})=>chrome.webview.postMessage({kind:'malva-desktop',id,action,...extra});
       const palette=(dark,background,foreground,border,hover)=>({theme:{dark,background,foreground,border,hover}});
       chrome.webview.addEventListener('message',e=>{
         if(e.data.kind==='malva-desktop-result') fetch('/qa-bridge',{method:'POST',body:JSON.stringify(e.data)});
       });
       history.pushState(null,'','/gui/account/?desktop=1');
       send('account-theme','theme',palette(true,'#151719','#edefee','#26282a','#202325'));
       send('vote-1','notifyMemoryVotes',{revision:'a'.repeat(64)});
       send('chat-1','notifyChatMessage',{revision:'b'.repeat(64),current:true,initials:'Q'});
       send('reject-vote-title','notifyMemoryVotes',{revision:'a'.repeat(64),title:'not allowed'});
       send('reject-vote-uppercase','notifyMemoryVotes',{revision:'A'.repeat(64)});
       send('reject-chat-message','notifyChatMessage',{revision:'a'.repeat(64),current:false,body:'not allowed'});
       send('reject-chat-bad-png','notifyChatMessage',{revision:'a'.repeat(64),current:false,avatar:'data:image/png;base64,AAAA'});
       send('reject-account-get','get');
       send('reject-account-update-status','getUpdateStatus');
       send('reject-account-local-mode','setLocalActionMode',{mode:'direct'});
       setTimeout(()=>{
       history.pushState(null,'','/gui/settings/?desktop=1');
       send('get-1','get');
       send('theme-light','theme',palette(false,'#fbfcfd','#121417','#e2e3e4','#f4f6f7'));
       send('theme-dark','theme',palette(true,'#151719','#edefee','#26282a','#202325'));
       send('configure-1','configure');
       send('update-1','checkUpdate');
       send('startup-1','setStartup',{value:true});
       send('actions-1','setLocalActions',{value:false});
       send('local-mode-1','setLocalActionMode',{mode:'ask'});
       send('reject-local-mode','setLocalActionMode',{mode:true});
       send('reject-command','launch',{value:true});
       send('reject-url','configure',{url:'https://example.net/'});
       send('reject-executable','checkUpdate',{executable:'calc.exe'});
       send('reject-bool','setStartup',{value:'true'});
       send('reject-additional','get',{extra:true});
       send('reject-update-status-extra','getUpdateStatus',{url:'https://example.net/'});
       send('reject-theme','theme',palette(false,'url(file://test)','#121417','#e2e3e4','#f4f6f7'));
       send('reject-large','get',{extra:'x'.repeat(2048)});
       send('invalid id','get');
       },250);
       setInterval(async()=>{if((await fetch('/qa-wrong-route')).status===200)location.href='/gui/unexpected';},250);
       </script><iframe src=""/child""></iframe>";

    const string LegacyHtml=@"<style>
:root { color-scheme:light; --color-surface:#fff;--color-bg-secondary:#f4f4f5;--color-bg-tertiary:#e4e4e7;--color-text:#09090b;--color-border:rgba(0,0,0,.08); }
:root.dark { color-scheme:dark; --color-surface:#121214;--color-bg-secondary:#121214;--color-bg-tertiary:#18181b;--color-text:#ededef;--color-border:rgba(255,255,255,.09); }
</style><script>
let previous=-1;
chrome.webview.addEventListener('message',e=>{
  if(e.data.kind==='malva-desktop-result' || e.data.kind==='malva-desktop-chat-poll')
    fetch('/qa-bridge',{method:'POST',body:JSON.stringify(e.data)});
});
setInterval(async()=>{
  const mode=Number(await (await fetch('/qa-legacy-mode')).text());
  if(mode===previous)return;
  previous=mode;
  document.documentElement.classList.toggle('dark',mode>0 && mode<4);

  if(mode===2){
    chrome.webview.postMessage({kind:'malva-desktop',id:'partial-version-test',action:'getUpdateStatus'});
    chrome.webview.postMessage({kind:'malva-desktop',id:'partial-check-test',action:'checkUpdate'});
  }
  if(mode===3){
    chrome.webview.postMessage({kind:'malva-desktop',id:'legacy-becomes-modern',action:'get'});
    chrome.webview.postMessage({kind:'malva-desktop',id:'modern-theme-test',action:'theme',
      theme:{dark:true,background:'#131517',foreground:'#efeff1',border:'#26282a',hover:'#202123'}});
  }
  if(mode===5){
    chrome.webview.postMessage({kind:'malva-desktop',id:'hidden-vote',action:'notifyMemoryVotes',revision:'a'.repeat(64)});
    chrome.webview.postMessage({kind:'malva-desktop',id:'hidden-chat',action:'notifyChatMessage',revision:'b'.repeat(64),current:true});
  }
},160);
</script>";

    [STAThread] static int Main(string[] args)
    {
        bool child=args.Length==4 && args[0]=="--restart-test";
        if(args.Length!=2 && !child)return 2;
        EmbeddedBrowser.Register();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(child)return DesktopRestartTest.Child(new Uri(args[1]),args[2],args[3]);
        var uri=new Uri(args[0]);
        var profile=args[1];
        red=FakePortrait(Color.DarkRed);blue=FakePortrait(Color.Blue);
        using(fixture=new HttpListener()){
            fixture.Prefixes.Add(uri.AbsoluteUri);
            fixture.Start();
            ThreadPool.QueueUserWorkItem(delegate{Serve();});
            using(var form=new Form{Text="Lyrael QA - data ficticia",Size=new Size(260,100),ShowInTaskbar=false}){
                form.Shown+=async delegate{
                    try{await Verify(uri,profile);await DesktopRestartTest.Verify(profile);exitCode=0;}
                    catch(Exception ex){Console.Error.WriteLine(ex.ToString());}
                    finally{form.Close();}
                };
                Application.Run(form);
            }
            fixture.Stop();
        }
        return exitCode;
    }

    static byte[] FakePortrait(Color color)
    {
        using(var b=new Bitmap(192,192,PixelFormat.Format32bppArgb))
        using(var g=Graphics.FromImage(b))
        using(var m=new MemoryStream()){
            g.Clear(color);b.Save(m,ImageFormat.Png);return m.ToArray();
        }
    }

    static void Serve()
    {
        while(fixture.IsListening){
            try{
                var request=fixture.GetContext();
                using(var output=request.Response){
                    var path=request.Request.Url.AbsolutePath;
                    if(path=="/v1/lyrael/portrait"){
                        Interlocked.Increment(ref seesPortrait);
                        output.ContentType="image/png";
                        if(mode==3||(request.Request.Headers["Cookie"]??"").IndexOf("qa=yes",StringComparison.Ordinal)<0){output.StatusCode=401;}
                        else if(mode==2){output.StatusCode=204;}
                        else {var image=mode==0?red:blue;output.ContentLength64=image.Length;output.OutputStream.Write(image,0,image.Length);}
                    }else if(path=="/qa-legacy-mode"){
                        var body=System.Text.Encoding.UTF8.GetBytes(legacyMode.ToString());
                        output.ContentType="text/plain";output.ContentLength64=body.Length;output.OutputStream.Write(body,0,body.Length);
                    }else if(path=="/qa-bridge"){
                        using(var reader=new StreamReader(request.Request.InputStream))desktopResults.Enqueue(reader.ReadToEnd());
                        output.StatusCode=204;
                    }else if(path=="/qa-wrong-route"){
                        output.StatusCode=tryWrongRoute?200:204;
                    }else if(path=="/gui/unexpected" || path=="/child"){
                        if(path=="/gui/unexpected")Interlocked.Increment(ref servedNewPage);else Interlocked.Increment(ref servedFrame);
                        var name=path=="/gui/unexpected"?"other":"child";
                        var body=System.Text.Encoding.UTF8.GetBytes("<script>"+
                            "chrome.webview.postMessage({kind:'malva-desktop',id:'reject-"+name+"',action:'get'});"+
                            "chrome.webview.postMessage({kind:'malva-desktop',id:'reject-notice-"+name+"',action:'notifyChatMessage',revision:'b'.repeat(64),current:false});"+
                            "chrome.webview.postMessage({kind:'malva-desktop',id:'reject-vote-"+name+"',action:'notifyMemoryVotes',revision:'b'.repeat(64)});</script>");
                        output.ContentType="text/html; charset=utf-8";output.ContentLength64=body.Length;output.OutputStream.Write(body,0,body.Length);
                    }else if(path=="/gui/lyrael-relationship"){
                        if((request.Request.Headers["Cookie"]??"").IndexOf("qa=yes",StringComparison.Ordinal)<0)output.StatusCode=401;
                        else{
                            Interlocked.Increment(ref seenRelationship);
                            var fixedPage=System.Text.Encoding.UTF8.GetBytes("<!doctype html><title>Relación con Malva (fixture)</title>");
                            output.ContentType="text/html; charset=utf-8";output.ContentLength64=fixedPage.Length;output.OutputStream.Write(fixedPage,0,fixedPage.Length);
                        }
                    }else if(path=="/gui/dashboard-section" || path=="/gui/browser-window" || path=="/gui/call-window"){
                        if(path=="/gui/call-window"){
                            if(request.Request.RawUrl!="/gui/call-window")output.StatusCode=400;
                            Interlocked.Increment(ref seenCallWindow);
                        }
                        if((request.Request.Headers["Cookie"]??"").IndexOf("qa=yes",StringComparison.Ordinal)<0)output.StatusCode=401;
                        else{
                            var panel=System.Text.Encoding.UTF8.GetBytes("<!doctype html><title>Panel de ensayo</title><p>Ventana auxiliar.</p>");
                            output.ContentType="text/html; charset=utf-8";output.ContentLength64=panel.Length;output.OutputStream.Write(panel,0,panel.Length);
                        }
                    }else if(path=="/gui/" && unavailable){
                        output.StatusCode=503;
                    }else if(path=="/gui/"||path=="/gui/manifest.webmanifest"){
                        output.ContentType="text/html; charset=utf-8";
                        if(path=="/gui/"){
                            Interlocked.Increment(ref seenGui);
                            output.AppendHeader("Set-Cookie","qa=yes; Path=/; HttpOnly; SameSite=Strict; Max-Age=1200");
                        }
                        var bytes=System.Text.Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>OpenJarvis (fixture)</title><h1>Lyrael local QA</h1>"+(path=="/gui/"?(legacy?LegacyHtml:BridgeHtml):""));
                        output.ContentLength64=bytes.Length;output.OutputStream.Write(bytes,0,bytes.Length);
                    }else{Interlocked.Increment(ref ignoredRequests);output.StatusCode=404;}
                }
            }catch(HttpListenerException){break;}catch(ObjectDisposedException){break;}catch(Exception ex){Console.Error.WriteLine(ex.Message);}
        }
    }

    static async Task Require(Func<bool> predicate,string check)
    {
        for(int i=0;i<100;i++){if(predicate()){Console.WriteLine("Passed: "+check);return;}await Task.Delay(150);}
        throw new Exception("Timeout: "+check);
    }

    static void ColorIcon(Icon icon)
    {
        using(var bmp=icon.ToBitmap())lastIcon=bmp.GetPixel(bmp.Width/2,bmp.Height/2);
    }

    static void CheckShortcut(Icon icon,string profile)
    {
        if(icon==null)return;
        var target=System.Reflection.Assembly.GetExecutingAssembly().Location;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        var shortcut=Path.Combine(profile,"fixture.lnk");
        dynamic link=shell.CreateShortcut(shortcut);
        link.TargetPath=target;link.Save();
        var path=Path.Combine(profile,"fixture.ico");
        using(var file=File.Create(path))icon.Save(file);
        if(!WindowsBrandIcon.ApplyShortcut(shortcut,target,path))throw new Exception("Could not update the Windows shortcut");
        dynamic changed=shell.CreateShortcut(shortcut);
        if(!((string)changed.IconLocation).StartsWith(path+",",StringComparison.OrdinalIgnoreCase))
            throw new Exception("The Windows shortcut did not receive its portrait");
        if(WindowsBrandIcon.ApplyShortcut(shortcut,target+".different",path))
            throw new Exception("Modified a shortcut pointing to a different app");
        using(var loaded=new Icon(path))
        using(var bitmap=loaded.ToBitmap())
            if(bitmap.GetPixel(bitmap.Width/2,bitmap.Height/2).R<100)throw new Exception("The shortcut icon did not retain the portrait");
        WindowsBrandIcon.Update(profile,target,icon);
        using(var cached=WindowsBrandIcon.ReadCached(profile)){
            if(cached==null)throw new Exception("The cached portrait was not available at startup");
            using(var bitmap=cached.ToBitmap())
                if(bitmap.GetPixel(bitmap.Width/2,bitmap.Height/2).R<100)throw new Exception("Incorrect cached portrait");
        }
        Console.WriteLine("Passed: real Windows shortcut uses the authenticated portrait; other targets are ignored");
    }

    static void CheckTray(DesktopTrayMenu menu,string[] palettes,string profile)
    {
        if(menu.Items.Count!=1 || menu.Items[0].Text!="Salir")throw new Exception("Tray must have exactly one Exit command");
        if(palettes.Length!=2)throw new Exception("Expected two palettes");
        using(var previews=new Bitmap(384,228))
        using(var canvas=Graphics.FromImage(previews)){
            canvas.Clear(Color.FromArgb(108,105,125));
            int row=0;
            foreach(var encoded in palettes){
                var palette=TrayPalette.Decode(encoded);
                if(palette==null)throw new Exception("Invalid captured palette");
                menu.UsePalette(palette);
                menu.Show(new Point(120,120));
                menu.Refresh();
                if(menu.Width<120 || menu.Items[0].Bounds.Width<menu.Width-20)
                    throw new Exception("Native tray layout width: "+menu.Width+" / "+menu.Items[0].Bounds);
                if(!menu.PresentedWithAlpha || menu.Region!=null)throw new Exception("Native tray did not use continuous transparency");
                if(!SystemInformation.HighContrast && menu.Palette.Background.ToArgb()!=palette.Background.ToArgb())
                    throw new Exception("Tray palette does not come from web");
                foreach(bool hover in new[]{false,true}){
                    using(var image=menu.Snapshot(hover)){
                        CheckTrayPixels(image,menu.Items[0].Bounds,hover?menu.Palette.Hover:menu.Palette.Background);
                        if(image.GetPixel(2,menu.Height/2).ToArgb()!=menu.Palette.Background.ToArgb() ||
                            image.GetPixel(menu.Width-3,menu.Height/2).ToArgb()!=menu.Palette.Background.ToArgb())
                            throw new Exception("Hover paint overlaps the surface margin");
                        canvas.DrawImageUnscaled(image,hover?206:24,row*102+18);
                    }
                }
                menu.Items[0].Select();
                menu.Refresh();
                if(!menu.Items[0].Selected || !menu.PresentedWithAlpha)throw new Exception("Native tray selection did not repaint");
                menu.Close();
                if(menu.Visible)throw new Exception("Native tray did not close");
                Console.WriteLine("Passed: real native layered tray, centered label and alpha corners / "+(palette.Dark?"dark":"light"));
                row++;
            }
            previews.Save(Path.Combine(profile,"tray-preview.png"));
        }
        foreach(int percent in new[]{100,125,150,200}){
            int pad=6*percent/100,width=146*percent/100,height=48*percent/100;
            var item=Rectangle.FromLTRB(pad,pad,width-pad,height-pad);
            var night=TrayPalette.Default(true);
            using(var image=DesktopTrayMenu.Render(width,height,item,12*percent/100,8*percent/100,
                13f*percent/100,night,false,false,"Salir"))
                CheckTrayPixels(image,item,night.Background);
            Console.WriteLine("Passed: label and corner compositing at "+percent+"% scale");
        }
    }

    static void CheckTrayPixels(Bitmap image,Rectangle item,Color fill)
    {
        int w=image.Width,h=image.Height;
        if(image.GetPixel(0,0).A!=0 || image.GetPixel(w-1,0).A!=0 ||
            image.GetPixel(0,h-1).A!=0 || image.GetPixel(w-1,h-1).A!=0)
            throw new Exception("Tray corners are not fully transparent");
        int mixed=0;
        for(int y=0;y<item.Top;y++)for(int x=0;x<w/4;x++){
            var p=image.GetPixel(x,y);
            if(p.A>0 && p.A<255){
                mixed++;
                if(fill.R<60 && p.R>95)throw new Exception("Light halo in the dark menu");
            }
        }
        if(mixed<3)throw new Exception("Tray corners do not have a smooth alpha transition");
        int minX=w,maxX=-1,minY=h,maxY=-1;
        for(int y=h/2-item.Height/4;y<=h/2+item.Height/4;y++)
            for(int x=w/4;x<w-w/4;x++){
                var p=image.GetPixel(x,y);
                if(p.A==255 && Math.Abs(p.R-fill.R)+Math.Abs(p.G-fill.G)+Math.Abs(p.B-fill.B)>80){
                    minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                }
            }
        if(maxX<minX || maxY<minY || Math.Abs((minX+maxX+1)/2f-w/2f)>2 ||
            Math.Abs((minY+maxY+1)/2f-(item.Top+item.Height/2f))>2.5 ||
            Math.Abs((minY+maxY+1)/2f-h/2f)>3.5)
            throw new Exception("The Exit label is not centered: "+minX+","+maxX+" / "+minY+","+maxY+
                "; menu="+w+"x"+h+"; item="+item);
    }

    static Task<DesktopResult> Capture(DesktopRequest r)
    {
        desktopCalls.Add(r.Id);
        if(r.Id=="local-mode-1" && r.LocalMode!=LocalActionMode.Ask)throw new Exception("Invalid supported local-mode payload");
        if(r.Palette!=null && r.Id!="account-theme")desktopPalettes.Add(r.Palette.Encode());
        return Task.FromResult(new DesktopResult{id=r.Id,ok=true,state=new DesktopState{
            server="http://127.0.0.1/fixture",status="online",version="0.1.5",
            startup=r.Value,localActions=false,activity=new[]{"fixture activity"}}});
    }


    static void CheckCaption(LyraelChatWindow window,string expectedBg,string expectedText)
    {
        if(!window.MinimizeBox || !window.MaximizeBox || !window.ControlBox ||
           window.FormBorderStyle!=FormBorderStyle.Sizable)
            throw new Exception("Native caption controls or sizing behavior were removed");
        if(SystemInformation.HighContrast)return;
        Color bg,fg;
        if(!TrayPalette.TryColor(expectedBg,out bg) || !TrayPalette.TryColor(expectedText,out fg) ||
           window.BackColor.ToArgb()!=bg.ToArgb())
            throw new Exception("Window surface did not follow the web palette: "+window.BackColor+" expected "+expectedBg);
        using(var version=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")){
            int build;
            if(version==null || !Int32.TryParse(version.GetValue("CurrentBuildNumber") as string,out build) || build<22000)return;
        }
        // Win11 documents these colors as set-only. Check the actual return
        // codes recorded by the form when Windows accepted the theme.
        if(!window.UsesAppCaption)
            throw new Exception("Windows 11 did not accept the app's caption colors.");
    }

    static async Task TestLegacyTransition(Uri origin,string profile,WindowPlacement placement)
    {
        legacy=true;
        var colors=new List<string>();
        var requests=new List<string>();
        var state=new DesktopState{server=origin.AbsoluteUri,status="online",version="0.1.5",startup=true,
            localActions=false,activity=new[]{"isolated activity"}};
        Func<DesktopRequest,Task<DesktopResult>> handler=request=>{
            requests.Add(request.Id);
            if(request.Palette!=null)colors.Add(request.Palette.Encode());
            if(request.Action=="getUpdateStatus")return Task.FromResult(LyraelDesktop.ReadUpdateStatus(request.Id));
            return Task.FromResult(new DesktopResult{id=request.Id,ok=true,state=request.Palette==null?state:null});
        };
        DesktopSettingsDialog fallback=null;
        using(var compat=new LyraelChatWindow(origin,profile,_=>{},_=>{},placement,_=>{},500,
            desktop:handler,recover:()=>{},showDesktopSettings:()=>{
                fallback=new DesktopSettingsDialog(r=>{r.Id=r.Action;return handler(r);});fallback.Show();
            }))
        {
            compat.Present();
            await compat.Initialize();
            await Require(()=>colors.Any(x=>x=="light|#ffffff|#09090b|#ebebeb|#e4e4e7"),"legacy web sampled its light CSS with alpha compositing");
            CheckCaption(compat,"#ffffff","#09090b");
            var entry=(Button)compat.Controls.Find("DesktopCompatibilitySettings",true)[0];
            if(!entry.Visible)throw new Exception("Legacy web lost its native fallback");
            entry.PerformClick();
            await Require(()=>fallback!=null &&
                ((CheckBox)fallback.Controls.Find("StartWithWindows",true)[0]).Checked &&
                ((TextBox)fallback.Controls.Find("DesktopActivity",true)[0]).Text.Contains("isolated activity"),
                "native-only desktop fallback opened with actual controls and current state");
            var local=(ComboBox)fallback.Controls.Find("LocalActionMode",true)[0];
            if(local.Items.Count!=3 || local.SelectedIndex!=0 ||
               !local.Items[2].ToString().StartsWith("Abrir sin preguntar"))throw new Exception("Local consent options missing");
            local.SelectedIndex=2;
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                .Invoke(local,new object[]{EventArgs.Empty});
            await Require(()=>requests.Contains(LocalActionConsent.SetMode) && local.SelectedIndex==0,
                "native consent selector sends requested mode and restores the host-reported choice");
            ((Button)fallback.Controls.Find("CheckForUpdate",true)[0]).PerformClick();
            if(!requests.Contains("checkUpdate"))throw new Exception("Legacy fallback did not dispatch native updater");
            fallback.Close();
            legacyMode=1;
            await Require(()=>colors.Any(x=>x.StartsWith("dark|#121214|#ededef|#27") && x.EndsWith("|#18181b")),
                "legacy theme switched to dark in the same live document");
            CheckCaption(compat,"#121214","#ededef");
            if(!entry.Visible)throw new Exception("A theme sample falsely hid the legacy controls");
            legacyMode=2;
            var installed=typeof(LyraelDesktop).Assembly.GetName().Version.ToString(3);
            await Require(()=>desktopResults.Any(x=>x.Contains("partial-version-test") && x.Contains("\"version\":\""+installed+"\"") && !x.Contains("state")) &&
                requests.Contains("partial-check-test"),"partial web read only the installed version and dispatched its update check");
            if(!entry.Visible)throw new Exception("Partial updater hid the native settings fallback");
            Console.WriteLine("Passed: updater-only frontend keeps native settings");
            legacyMode=3;
            await Require(()=>!entry.Visible && colors.Any(x=>x.StartsWith("dark|#131517|#efeff1|")),
                "real compatible handshake hid legacy controls and used explicit theme");
            CheckCaption(compat,"#131517","#efeff1");
            Console.WriteLine("Passed: real native caption follows live light, dark and custom web palettes");
            legacyMode=4;
            var count=colors.Count;
            await Task.Delay(700);
            if(colors.Count!=count || entry.Visible)throw new Exception("Legacy sampler overrode modern palette or controls");
            Console.WriteLine("Passed: stale legacy samples cannot overwrite a modern theme");
            compat.Close();
            if(compat.Visible || compat.IsForegroundChat())throw new Exception("Test window did not hide to tray");
            compat.PollChatNotices();
            legacyMode=5;
            await Require(()=>requests.Contains("hidden-vote") && requests.Contains("hidden-chat") &&
                desktopResults.Any(x=>x.Contains("malva-desktop-chat-poll")),"hidden WebView receives native poll and can still post both notification kinds");
            if(compat.Visible)throw new Exception("A notification request focused the app");
            compat.ClosePermanently();
        }
        legacy=false;
    }

    static async Task Verify(Uri uri,string profile)
    {
        if(!WindowPlacement.SelfTest())throw new Exception("monitor/unit");
        const string updateToken="0123456789abcdef0123456789abcdef";
        const string click="{\"kind\":\"malva-msi-update-click\",\"token\":\""+updateToken+"\",\"version\":\"0.1.20\"}";
        if(!LyraelUpdate.SupportsOrigin(new Uri("http://127.0.0.1:8001/gui/")) ||
           !LyraelUpdate.SupportsOrigin(new Uri(ManagedVoiceBridge.Origin+"/gui/")) ||
           LyraelUpdate.SupportsOrigin(new Uri("http://127.0.0.1:8002/gui/")) ||
           LyraelUpdate.SupportsOrigin(new Uri("https://127.0.0.1:8001/gui/")) ||
           LyraelUpdate.SupportsOrigin(new Uri("http://localhost:8001/gui/")) ||
           LyraelUpdate.SupportsOrigin(new Uri("http://example.test:8001/gui/")))
            throw new Exception("Unexpected native update origins.");
        if(LyraelUpdate.ReadClick(click,updateToken)!="0.1.20" || LyraelUpdate.ReadClick(click,Guid.NewGuid().ToString("N"))!=null
            || LyraelUpdate.ReadClick(click.Replace("0.1.20","0.1.20-preview"),updateToken)!=null
            || LyraelUpdate.ReadClick(click.Insert(click.Length-1,",\"url\":\"https://example.invalid\""),updateToken)!=null
            || DesktopRequest.Read("{\"kind\":\"malva-desktop\",\"id\":\"forged\",\"action\":\"installClickedUpdate\"}")!=null)
            throw new Exception("Silent MSI update requires its exact native click message and document token");
        Console.WriteLine("Passed: trusted update click parser rejects forged ordinary bridge calls, wrong tokens, prereleases and extra URLs");

        var origin=new Uri(uri,"/gui/");
        var normal=Screen.PrimaryScreen.WorkingArea;
        normal=new Rectangle(normal.X+80,normal.Y+70,Math.Min(620,normal.Width-100),Math.Min(520,normal.Height-90));
        WindowPlacement saved=null;
        using(var chat=new LyraelChatWindow(origin,profile,ColorIcon,x=>{throw new Exception("Unexpected local action");},
            new WindowPlacement(normal,false),x=>saved=x,500,desktop:Capture)){
            var voiceRoom=new Uri(origin,"/gui/lirael?desktop=1");
            if(!chat.DesktopSenderAllowed(voiceRoom,"voiceLink") || !chat.DesktopPage(voiceRoom,"voiceLink")
                || chat.DesktopPage(voiceRoom,"configure") || chat.DesktopSenderAllowed(voiceRoom,"configure")
                || chat.DesktopSenderAllowed(new Uri(origin,"/gui/lirael/other"),"voiceLink")
                || chat.DesktopSenderAllowed(new Uri("https://example.invalid/gui/lirael"),"voiceLink")
                || chat.DesktopPage(new Uri(origin,"/gui/dashboard-section"),"voiceLink"))
                throw new Exception("Main Lirael room must allow only its voice request without extending native controls");
            chat.Present();
            await chat.Initialize();
            await Require(()=>seenGui>0 && lastIcon.R>100 && lastIcon.B<30,"real embedded WebView2 chat using authenticated portrait");
            CheckShortcut(chat.Icon,profile);
            await DesktopDpiTest.Verify(chat);
            await Require(()=>desktopResults.Count>=10 && servedFrame>0,"real SPA WebView bridge replies to exact native settings and notification requests");
            var ids=new[]{"account-theme","get-1","theme-light","theme-dark","configure-1","update-1","startup-1","actions-1","local-mode-1","vote-1","chat-1"};
            if(!ids.OrderBy(x=>x).SequenceEqual(desktopCalls.OrderBy(x=>x)) || desktopResults.Any(x=>!x.Contains("malva-desktop-result")) ||
               !desktopResults.Any(x=>x.Contains("fixture activity") && x.Contains("0.1.5") && x.Contains("online")))
                throw new Exception("Unexpected dispatch, denied request, or state payload");
            Console.WriteLine("Passed: executable, URL, frame, extra fields, oversized payload, invalid ID and invalid colors denied");
            if(!desktopResults.Any(x=>x.Contains("account-theme") && !x.Contains("state")))
                throw new Exception("Account theme reply exposed desktop state");
            Console.WriteLine("Passed: Account route accepted theme without exposing local settings");
            if(new[]{"vote-1","chat-1"}.Any(id=>!desktopResults.Any(x=>x.Contains(id) && !x.Contains("state"))))
                throw new Exception("Notification acknowledgements exposed more than acknowledgement");
            Console.WriteLine("Passed: notification requests from the allowed account route expose no native state");
            int exits=0;
            using(var menu=new DesktopTrayMenu(()=>++exits)){
                CheckTray(menu,desktopPalettes.ToArray(),profile);
                ((ToolStripMenuItem)menu.Items[0]).PerformClick();
                if(exits!=1)throw new Exception("Exit did not invoke the native action");
            }
            if(chat.Text!="Malva")throw new Exception("Wrong native window name");
            var externalIcon=SendMessage(chat.Handle,0x7f,new IntPtr(1),IntPtr.Zero);
            if(externalIcon==IntPtr.Zero)throw new Exception("Taskbar window icon handle absent");
            using(var preview=Icon.FromHandle(externalIcon))
            using(var bmp=preview.ToBitmap())
                if(bmp.GetPixel(bmp.Width/2,bmp.Height/2).R<100 || bmp.GetPixel(0,0).A!=0)
                    throw new Exception("Taskbar icon does not show the rounded portrait");
            Console.WriteLine("Passed: actual Win32 window icon and name");
            // Keep the fixture inside its monitor even on 640 px headless Windows sessions.
            var adjusted=WindowPlacement.Fit(new Rectangle(normal.X+50,normal.Y+35,normal.Width-24,normal.Height-22),
                Screen.AllScreens.Select(screen=>screen.WorkingArea).ToArray(),Screen.PrimaryScreen.WorkingArea);
            chat.Bounds=adjusted; await Task.Delay(100);
            chat.Close();await Task.Delay(100);
            if(chat.Visible || saved==null || saved.Maximized || saved.Normal!=adjusted)throw new Exception("Position not saved");
            chat.Present();await Task.Delay(100);
            if(chat.Bounds!=adjusted)throw new Exception("Position not restored");
            Console.WriteLine("Passed: move, resize, close, reopen");
            chat.WindowState=FormWindowState.Maximized;await Task.Delay(120);
            chat.Close();await Task.Delay(100);
            if(saved==null || !saved.Maximized || saved.Normal!=adjusted)throw new Exception("Maximized state not saved");
            chat.Present();await Task.Delay(100);
            if(chat.WindowState!=FormWindowState.Maximized)throw new Exception("Maximized state not restored");
            mode=1;
            await Require(()=>lastIcon.B>220 && lastIcon.R<10,"new portrait from server refreshes native icon");
            var beforeAuthLoss=seesPortrait;
            mode=3;
            await Require(()=>seesPortrait>=beforeAuthLoss+2,"temporary authentication loss reached the portrait endpoint");
            if(lastIcon.B<=220 || lastIcon.R>=10)throw new Exception("Temporary authentication failure removed the icon");
            mode=2;
            await Require(()=>lastIcon.B<220||lastIcon.R>10,"removed portrait restores default");
            tryWrongRoute=true;
            await Require(()=>servedNewPage>0,"real WebView2 navigated to a non-chat path on same origin");
            await Task.Delay(350);
            if(!ids.OrderBy(x=>x).SequenceEqual(desktopCalls.OrderBy(x=>x)))throw new Exception("Desktop bridge accepted a same-origin non-chat document");
            tryWrongRoute=false;
            int votes=seenRelationship;
            chat.Hide();
            chat.PresentMemoryVotes();
            await Require(()=>chat.Visible && seenRelationship>votes,"native vote click target opens fixed same-origin Relación con Malva with existing session");
            await VerifyDetached(chat,origin);
            chat.ClosePermanently();
            if(Application.OpenForms.OfType<MalvaDetachedWindow>().Any())throw new Exception("Detached window survived app exit");
        }
        var previous=saved;
        using(var reopened=new LyraelChatWindow(origin,profile,ColorIcon,x=>{},previous,x=>saved=x,500)){
            reopened.Present();
            if(reopened.WindowState!=FormWindowState.Maximized)throw new Exception("New window did not restore maximized");
            reopened.WindowState=FormWindowState.Normal;
            await Task.Delay(120);
            if(reopened.Bounds!=previous.Normal)throw new Exception("Restored nonmaximized bounds changed: actual="+reopened.Bounds+" expected="+previous.Normal);
            reopened.ClosePermanently();
        }
        Console.WriteLine("Passed: fresh window restores maximized and previous normal bounds");
        unavailable=true;
        int recoverCalls=0;
        using(var offline=new LyraelChatWindow(origin,profile,_=>{},_=>{},previous,_=>{},500,recover:()=>++recoverCalls)){
            offline.Present();
            await offline.Initialize();
            var retry=(Button)offline.Controls.Find("RetryServer",true)[0];
            var configure=(Button)offline.Controls.Find("ChangeServer",true)[0];
            await Require(()=>retry.Visible && configure.Visible,"unavailable server offers visible native recovery");
            configure.PerformClick();
            if(recoverCalls!=1)throw new Exception("Recovery did not invoke configuration");
            int attempts=seenGui;
            unavailable=false;
            retry.PerformClick();
            await Require(()=>seenGui>attempts && !retry.Visible,"native retry opens /gui/ again");
            offline.ClosePermanently();
        }
        await TestLegacyTransition(origin,profile,previous);
        CheckChatNoticePopup(profile);
    }

    static void CheckChatNoticePopup(string profile)
    {
        if(!ChatNotice.InteractiveDesktop()){
            Console.WriteLine("Skipped: foreground/popup visual check requires an interactive desktop");
            return;
        }
        int clicked=0;
        var before=GetForegroundWindow();
        const string pixel="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC";
        byte[] png;
        if(!ChatNotice.ReadAvatar(pixel,out png))throw new Exception("Synthetic portrait rejected");
        using(var popup=new ChatNoticePopup(png,"Q",TrayPalette.Default(true),()=>++clicked,
                                            "Grupo de ensayo","Cuenta de ensayo","Mensaje de ensayo visible en dos líneas.")){
            if(popup.AccessibleName!="Grupo de ensayo · Cuenta de ensayo" ||
               popup.AccessibleDescription!="Mensaje de ensayo visible en dos líneas.")
                throw new Exception("Rich chat notice exposes the intended heading, sender and text");
            popup.Present();
            if(!IsWindowVisible(popup.Handle) || popup.Handle==GetForegroundWindow())
                throw new Exception("A chat notice tried to steal focus");
            using(var picture=popup.Snapshot()){
                picture.Save(Path.Combine(profile,"chat-notice-preview.png"));var avatar=picture.GetPixel(popup.LogicalToDeviceUnits(30),picture.Height/2);
                if(avatar.R<200 || avatar.B>50 || picture.GetPixel(0,0).A!=0)
                    throw new Exception("Chat notice did not use a circular portrait and transparent corner: "+avatar+" corner="+picture.GetPixel(0,0));
            }
            var inside=new IntPtr(20|(20<<16));
            SendMessage(popup.Handle,0x0201,new IntPtr(1),inside);
            SendMessage(popup.Handle,0x0202,IntPtr.Zero,inside);
            if(clicked!=1 || (!popup.IsDisposed && IsWindowVisible(popup.Handle)))throw new Exception("Chat notice click did not dismiss and open");
        }
        var phrase=MemoryVoteNotice.Message(new string('1',64));
        if(phrase==MemoryVoteNotice.Body || phrase==MemoryVoteNotice.Message(new string('2',64)))
            throw new Exception("Vote reminder did not use varied, generic phrases");
        using(var vote=new ChatNoticePopup(png,"M",TrayPalette.Default(true),()=>++clicked,"Malva",null,phrase)){
            if(vote.AccessibleName!="Malva" || vote.AccessibleDescription!=phrase)
                throw new Exception("Vote notice does not expose generic copy from Malva");
            vote.Present();
            if(IsWindowVisible(vote.Handle)==false || vote.Handle==GetForegroundWindow())
                throw new Exception("Vote notice should present without focus");
        }
        Console.WriteLine("Passed: private desktop cards show chat context or generic vote copy, keep their portrait and do not steal focus");
    }

    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam);
}
