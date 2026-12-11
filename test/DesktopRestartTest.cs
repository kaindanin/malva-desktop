using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

// Runs the production WebView window in separate processes with one disposable
// profile and a loopback-only GUI. No real session or installation is touched.
internal static class DesktopRestartTest
{
    static volatile bool guiUnavailable,oldShell,localActionFixture;
    static int heads,warmups,foreignFrameVisits;
    static readonly ConcurrentQueue<string> reports=new ConcurrentQueue<string>();
    const string Worker=@"self.addEventListener('install',()=>self.skipWaiting());
self.addEventListener('activate',ev=>ev.waitUntil(self.clients.claim()));
function shell(report){return new Response('<!doctype html><script>fetch(\""/qa-report\"",{method:\""POST\"",body:\""'+report+'\""})</script>',{headers:{'Content-Type':'text/html'}});}
self.addEventListener('fetch',ev=>{
  const path=new URL(ev.request.url).pathname;
  if(ev.request.mode==='navigate'&&path==='/gui/')ev.respondWith(shell('stale-shell'));
  if(ev.request.mode==='navigate'&&path==='/gui/fixture-next')ev.respondWith(shell('worker-restored'));
});";
    const string Old=@"<!doctype html><title>Old GUI from network</title><script>
(async()=>{
  localStorage.setItem('test-draft','keep-me');
  const c=await caches.open('test-retained-store');
  await c.put('/qa-cached-draft',new Response('keep-cache'));
  await navigator.serviceWorker.register('/gui/fixture-worker.js');
  await navigator.serviceWorker.ready;
  if(!navigator.serviceWorker.controller)await new Promise(r=>navigator.serviceWorker.addEventListener('controllerchange',r,{once:true}));
  await fetch('/qa-report',{method:'POST',body:'seed-network'});
  setTimeout(()=>location.reload(),1000);
})().catch(err=>fetch('/qa-report',{method:'POST',body:'error:'+err.message}));
</script>";
    const string Fresh=@"<!doctype html><title>Fresh GUI from network</title><script>
(async()=>{
  const cache=await caches.open('test-retained-store');
  const entry=await cache.match('/qa-cached-draft');
  const registration=await navigator.serviceWorker.getRegistration('/gui/');
  const kept=localStorage.getItem('test-draft')==='keep-me' && !!entry && await entry.text()==='keep-cache' && !!registration;
  await fetch('/qa-report',{method:'POST',body:kept?'new-and-kept':'new-lost-profile'});
  setTimeout(()=>location.replace('/gui/fixture-next'),1000);
})().catch(err=>fetch('/qa-report',{method:'POST',body:'error:'+err.message}));
</script>";

    internal static async Task Verify(string root)
    {
        var profile=Path.Combine(root,"restart-real-webview");
        Directory.CreateDirectory(profile);
        var sock=new TcpListener(IPAddress.Loopback,0);
        sock.Start();int port=((IPEndPoint)sock.LocalEndpoint).Port;sock.Stop();
        var server=new Uri("http://127.0.0.1:"+port+"/");
        using(var listener=new HttpListener()){
            listener.Prefixes.Add(server.AbsoluteUri);
            listener.Prefixes.Add("http://localhost:"+port+"/");
            listener.Start();
            var loop=Task.Run(()=>Serve(listener));
            try{
                await CheckStatus(server);
                oldShell=true;
                await RunChild(server,profile,"seed");
                Assert(reports.Contains("seed-network|cookie") && reports.Contains("stale-shell|cookie"),
                    "A real old service worker must keep serving stale HTML before the restart");
                oldShell=false;
                int restored=Count("worker-restored|cookie");
                await RunChild(server,profile,"normal");
                Assert(Count("new-and-kept|cookie")==1 && Count("worker-restored|cookie")==restored+1,
                    "A new process must serve fresh HTML, keep cookies/storage, and restore normal service worker behavior");
                int initialWarmups=warmups;
                await RunChild(server,profile,"tray");
                Assert(warmups>initialWarmups && Count("new-and-kept|cookie")==2 && Count("worker-restored|cookie")==restored+2,
                    "A tray startup must stay hidden, then open a fresh GUI with its previous session and worker");
                Console.WriteLine("Passed: fresh GUI across two real WebView2 process restarts with a stale service worker, cookies, local and cache storage");
                Console.WriteLine("Passed: hidden tray startup, saved maximized bounds, and normal service worker behavior restored after startup");
                localActionFixture=true;
                await CheckLocalActions(server,root);
            }finally{listener.Stop();}
            await loop;
        }
    }

    static int Count(string entry){return reports.Count(x=>x==entry);}
    static void Assert(bool truth,string message){if(!truth)throw new InvalidOperationException(message+" ("+String.Join(", ",reports)+")");}

    static async Task CheckStatus(Uri server)
    {
        using(var client=new System.Net.Http.HttpClient())
        using(var health=await client.GetAsync(new Uri(server,"/health")))
            Assert((int)health.StatusCode==503,"Fixture inference must be down");
        var state=new ServerReachability();
        var gui=new Uri(server,"/gui/");
        Assert(state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="online","GUI reachable with inference down");
        guiUnavailable=true;
        Assert(!state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="online","One failure cannot disconnect");
        guiUnavailable=false;
        Assert(!state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="online","Good probe resets failed streak");
        guiUnavailable=true;
        Assert(!state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="online","A new failure after recovery cannot disconnect");
        Assert(state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="offline","Two consecutive failures disconnect");
        Assert(!state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="offline","No repeated state transition for same outage");
        guiUnavailable=false;
        Assert(state.Observe(await ServerReachability.ProbeAsync(gui)) && state.Status=="online" && heads==7,"Recovery confirmed using the GUI HEAD path");
        Console.WriteLine("Passed: Web connection is independent of Ollama (fixture returns /health 503), two failed checks required, one reconnect transition");
    }

    static async Task CheckLocalActions(Uri server,string root)
    {
        var profile=Path.Combine(root,"local-links-real-webview");
        Directory.CreateDirectory(profile);
        var actions=new List<string>();
        var clickedActions=new List<string>();
        var normal=Screen.PrimaryScreen.WorkingArea;
        using(var chat=new LyraelChatWindow(new Uri(server,"/gui/"),profile,_=>{},value=>actions.Add(value),
                new WindowPlacement(normal,false),_=>{},onClickedLocal:value=>clickedActions.Add(value))){
            try{
                chat.Present();await chat.Initialize();
                for(int i=0;i<80 && Count("local-links-ready|missing")==0;i++)await Task.Delay(100);
                Assert(Count("local-links-ready|missing")==1 && actions.Count==0 && clickedActions.Count==0,
                    "A synthetic click or an unverified message must not launch");
                var web=FindWebView(chat);
                Assert(web!=null,"Fixture WebView must be available");
                await PressLink(web,20,61);
                await Task.Delay(250);
                Assert(actions.Count==0 && clickedActions.Count==0,"A suffix must not dispatch: "+String.Join(", ",actions));
                Assert(foreignFrameVisits==1 && Count("foreign-frame-executed|missing")==1,"Foreign loopback frame loaded for the origin test");
                await PressLink(web,26,133);
                for(int i=0;i<25 && Count("foreign-clicked|missing")==0;i++)await Task.Delay(100);
                Assert(actions.Count==0 && clickedActions.Count==0 && Count("foreign-clicked|missing")==1,
                    "A real click in a foreign embedded origin must not dispatch: "+String.Join(", ",actions));
                await PressLink(web,20,16);
                for(int i=0;i<25 && clickedActions.Count==0;i++)await Task.Delay(100);
                await PressLink(web,20,218);
                for(int i=0;i<25 && clickedActions.Count<2;i++)await Task.Delay(100);
                Assert(actions.Count==0 && clickedActions.SequenceEqual(new[]{"lyrael-local:open-calculator","lyrael-local:open-notepad"}),
                    "Matching clicks must use the trusted path once each; direct: "+String.Join(", ",clickedActions)+
                    "; fallback: "+String.Join(", ",actions)+"; foreground: "+chat.IsForegroundChat());
                await PressLink(web,20,263);
                for(int i=0;i<25 && actions.Count==0;i++)await Task.Delay(100);
                Assert(actions.SequenceEqual(new[]{"lyrael-local:open-calculator"}) && clickedActions.Count==2,
                    "Unmarked older links still use the confirmation path");
                Console.WriteLine("Passed: real click on each exact marked link uses the direct-capable path once; old links still confirm and other requests do not launch");
            }finally{chat.ClosePermanently();}
        }
    }

    static WebView2 FindWebView(Control parent)
    {
        foreach(Control item in parent.Controls){
            var web=item as WebView2??FindWebView(item);
            if(web!=null)return web;
        }
        return null;
    }

    static async Task PressLink(WebView2 web,int x,int y)
    {
        var coords="\"x\":"+x+",\"y\":"+y+",\"button\":\"left\",\"clickCount\":1";
        await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","{\"type\":\"mousePressed\","+coords+"}");
        await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent","{\"type\":\"mouseReleased\","+coords+"}");
    }

    static async Task RunChild(Uri server,string profile,string phase)
    {
        var executable=Assembly.GetExecutingAssembly().Location;
        var flags="--restart-test "+server.AbsoluteUri+" \""+profile+"\" "+phase;
        using(var child=Process.Start(new ProcessStartInfo(executable,flags){UseShellExecute=false,CreateNoWindow=true})){
            bool finished=await Task.Run(()=>child.WaitForExit(36000));
            if(!finished){try{child.Kill();}catch{}throw new TimeoutException("Restart fixture: "+phase);}
            Assert(child.ExitCode==0,"Restart fixture failed: "+phase);
        }
    }

    static void Serve(HttpListener listener)
    {
        while(listener.IsListening){
            try{
                var context=listener.GetContext();
                var request=context.Request;
                var path=request.Url.AbsolutePath;
                using(var reply=context.Response){
                    if(path=="/health"){reply.StatusCode=503;continue;}
                    if(path=="/v1/lyrael/portrait"){reply.StatusCode=204;continue;}
                    if(path=="/qa-report" && request.HttpMethod=="POST"){
                        using(var read=new StreamReader(request.InputStream))
                            reports.Enqueue(read.ReadToEnd()+((request.Headers["Cookie"]??"").Contains("restart-session=keep")?"|cookie":"|missing"));
                        reply.StatusCode=204;continue;
                    }
                    if(path=="/qa-done"){
                        var key=request.QueryString["phase"];
                        var done=key=="seed"?Count("stale-shell|cookie")>0:
                            Count("worker-restored|cookie")>=(key=="tray"?2:1);
                        reply.StatusCode=done?204:404;continue;
                    }
                    if(path=="/qa-foreign-frame"){
                        Interlocked.Increment(ref foreignFrameVisits);
                        Send(reply,"<a id='foreign' data-malva-local-action target='_blank' href='lyrael-local:open-notepad'>Foreign frame</a>"+
                            "<script>fetch('/qa-report',{method:'POST',body:'foreign-frame-executed'});"+
                            "document.querySelector('#foreign').addEventListener('click',e=>"+
                            "fetch('/qa-report',{method:'POST',body:e.isTrusted?'foreign-clicked':'foreign-untrusted',keepalive:true}));</script>",
                            "text/html; charset=utf-8");continue;
                    }
                    if(path=="/gui/"){
                        if(localActionFixture){
                            var body="<!doctype html><style>body{margin:0}a,iframe{position:absolute;left:8px;width:210px;height:32px}iframe{top:116px}</style>"+
                                "<a data-malva-local-action href='lyrael-local:open-calculator' style='top:8px'>Allowed fixture</a>"+
                                "<a data-malva-local-action href='lyrael-local:open-calculator?file=x' style='top:53px'>Rejected suffix</a>"+
                                "<iframe src='http://localhost:"+request.Url.Port+"/qa-foreign-frame'></iframe>"+
                                "<a data-malva-local-action id='without-gesture' href='lyrael-local:open-notepad' style='top:165px'>Automatic</a>"+
                                "<a data-malva-local-action href='lyrael-local:open-notepad' style='top:210px'>Second allowed fixture</a>"+
                                "<a href='lyrael-local:open-calculator' style='top:255px'>Older fixture</a>"+
                                "<script>window.onload=()=>{document.querySelector('#without-gesture').click();"+
                                "chrome.webview.postMessage({kind:'malva-local-action-click',token:'unverified',intent:'lyrael-local:open-notepad'});"+
                                "fetch('/qa-report',{method:'POST',body:'local-links-ready'});}</script>";
                            Send(reply,body,"text/html; charset=utf-8");continue;
                        }
                        if(request.HttpMethod=="HEAD"){
                            Interlocked.Increment(ref heads);
                            reply.StatusCode=guiUnavailable?503:200;
                            reply.ContentType="text/html; charset=utf-8";continue;
                        }
                        if(oldShell)reply.AppendHeader("Set-Cookie","restart-session=keep; Path=/; HttpOnly; SameSite=Strict; Max-Age=1200");
                        reply.AppendHeader("Cache-Control","max-age=3600");
                        Send(reply,oldShell?Old:Fresh,"text/html; charset=utf-8");continue;
                    }
                    if(path=="/gui/manifest.webmanifest"){
                        Interlocked.Increment(ref warmups);
                        Send(reply,"{}","application/manifest+json");continue;
                    }
                    if(path=="/gui/fixture-worker.js"){Send(reply,Worker,"text/javascript; charset=utf-8");continue;}
                    if(path=="/gui/fixture-next"){
                        Send(reply,"<!doctype html><script>fetch('/qa-report',{method:'POST',body:'worker-not-restored'})</script>","text/html; charset=utf-8");continue;
                    }
                    reply.StatusCode=404;
                }
            }catch(HttpListenerException){break;}catch(ObjectDisposedException){break;}
        }
    }

    static void Send(HttpListenerResponse reply,string body,string mime)
    {
        var bytes=Encoding.UTF8.GetBytes(body);
        reply.ContentType=mime;reply.ContentLength64=bytes.Length;
        reply.OutputStream.Write(bytes,0,bytes.Length);
    }

    internal static int Child(Uri server,string profile,string phase)
    {
        int result=1;
        var screen=Screen.PrimaryScreen.WorkingArea;
        var normal=WindowPlacement.Fit(new Rectangle(screen.X+24,screen.Y+32,610,460),
            Screen.AllScreens.Select(x=>x.WorkingArea).ToArray(),screen);
        WindowPlacement saved=null;
        using(var signal=new Form{Opacity=0,ShowInTaskbar=false}){
            signal.Shown+=async delegate{
                try{
                    using(var chat=new LyraelChatWindow(new Uri(server,"/gui/"),profile,_=>{},_=>{},
                            new WindowPlacement(normal,true),value=>saved=value)){
                        try{
                            if(phase!="tray")chat.Present();
                            await chat.Initialize();
                            if(phase=="tray"){
                                await Task.Delay(350);
                                if(chat.Visible || !chat.StartHiddenAfterUpdate)throw new InvalidOperationException("Tray launch was brought to foreground");
                                chat.Present();
                            }
                            if(!chat.Visible || chat.WindowState!=FormWindowState.Maximized || chat.StartHiddenAfterUpdate)
                                throw new InvalidOperationException("Window or maximized placement did not restore correctly");
                            using(var client=new System.Net.Http.HttpClient()){
                                for(int i=0;i<165;i++){
                                    using(var reply=await client.GetAsync(new Uri(server,"/qa-done?phase="+phase)))
                                        if(reply.StatusCode==HttpStatusCode.NoContent){result=0;break;}
                                    await Task.Delay(150);
                                }
                            }
                            chat.WindowState=FormWindowState.Minimized;
                            if(!chat.StartHiddenAfterUpdate)throw new InvalidOperationException("Minimized UI would resume in foreground");
                            chat.Present();
                            chat.SavePosition();
                            if(saved==null || !saved.Maximized || saved.Normal!=normal)throw new InvalidOperationException("Normal bounds lost when saving maximized window");
                        }finally{chat.ClosePermanently();}
                    }
                }catch(Exception ex){Console.Error.WriteLine(ex.ToString());result=1;}
                finally{signal.Close();}
            };
            Application.Run(signal);
        }
        return result;
    }
}
