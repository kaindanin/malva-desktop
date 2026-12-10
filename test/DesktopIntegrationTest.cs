using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class DesktopIntegrationTest
{
    static int exitCode=1, mode, seesPortrait, seenGui, ignoredRequests;
    static Color lastIcon;
    static byte[] red,blue;
    static HttpListener fixture;

    [STAThread] static int Main(string[] args)
    {
        if(args.Length!=2)return 2;
        EmbeddedBrowser.Register();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var uri=new Uri(args[0]);
        var profile=args[1];
        red=FakePortrait(Color.DarkRed);blue=FakePortrait(Color.Blue);
        using(fixture=new HttpListener()){
            fixture.Prefixes.Add(uri.AbsoluteUri);
            fixture.Start();
            ThreadPool.QueueUserWorkItem(delegate{Serve();});
            using(var form=new Form{Text="Lyrael QA - data ficticia",Size=new Size(260,100),ShowInTaskbar=false}){
                form.Shown+=async delegate{
                    try{await Verify(uri,profile);exitCode=0;}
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
                        if((request.Request.Headers["Cookie"]??"").IndexOf("qa=yes",StringComparison.Ordinal)<0){output.StatusCode=401;}
                        else if(mode==2){output.StatusCode=204;}
                        else {var image=mode==0?red:blue;output.ContentLength64=image.Length;output.OutputStream.Write(image,0,image.Length);}
                    }else if(path=="/gui/"||path=="/health"){
                        output.ContentType="text/html; charset=utf-8";
                        if(path=="/gui/"){
                            Interlocked.Increment(ref seenGui);
                            output.AppendHeader("Set-Cookie","qa=yes; Path=/; HttpOnly; SameSite=Strict; Max-Age=1200");
                        }
                        var bytes=System.Text.Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>OpenJarvis (fixture)</title><h1>Lyrael local QA</h1>");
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
        Console.WriteLine("Passed: real Windows shortcut uses the authenticated portrait; other targets are ignored");
    }

    static async Task Verify(Uri uri,string profile)
    {
        if(!WindowPlacement.SelfTest())throw new Exception("monitor/unit");
        var origin=new Uri(uri,"/gui/");
        var normal=Screen.PrimaryScreen.WorkingArea;
        normal=new Rectangle(normal.X+80,normal.Y+70,Math.Min(620,normal.Width-100),Math.Min(520,normal.Height-90));
        WindowPlacement saved=null;
        using(var chat=new LyraelChatWindow(origin,profile,ColorIcon,x=>{throw new Exception("Unexpected local action");},
            new WindowPlacement(normal,false),x=>saved=x,500)){
            chat.Present();
            await chat.Initialize();
            await Require(()=>seenGui>0 && lastIcon.R>100 && lastIcon.B<30,"real embedded WebView2 chat using authenticated portrait");
            CheckShortcut(chat.Icon,profile);
            if(chat.Text!="Malva")throw new Exception("Wrong native window name");
            var externalIcon=SendMessage(chat.Handle,0x7f,new IntPtr(1),IntPtr.Zero);
            if(externalIcon==IntPtr.Zero)throw new Exception("Taskbar window icon handle absent");
            using(var preview=Icon.FromHandle(externalIcon))
            using(var bmp=preview.ToBitmap())
                if(bmp.GetPixel(bmp.Width/2,bmp.Height/2).R<100 || bmp.GetPixel(0,0).A!=0)
                    throw new Exception("Taskbar icon does not show the rounded portrait");
            Console.WriteLine("Passed: actual Win32 window icon and name");
            var adjusted=new Rectangle(normal.X+50,normal.Y+35,normal.Width-24,normal.Height-22);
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
            mode=2;
            await Require(()=>lastIcon.B<220||lastIcon.R>10,"removed portrait restores default");
            chat.ClosePermanently();
        }
        var previous=saved;
        using(var reopened=new LyraelChatWindow(origin,profile,ColorIcon,x=>{},previous,x=>saved=x,500)){
            reopened.Present();
            if(reopened.WindowState!=FormWindowState.Maximized)throw new Exception("New window did not restore maximized");
            reopened.WindowState=FormWindowState.Normal;
            await Task.Delay(120);
            if(reopened.Bounds!=previous.Normal)throw new Exception("Restored nonmaximized bounds changed");
            reopened.ClosePermanently();
        }
        Console.WriteLine("Passed: fresh window restores maximized and previous normal bounds");
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wparam,IntPtr lparam);
}
