using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class LyraelDesktop : ApplicationContext
{
    internal const string Settings = @"Software\LyraelDesktop";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DefaultUrl = "http://127.0.0.1:8001/gui/";
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem state, autorun, local;
    readonly System.Windows.Forms.Timer pulse, openPoll;
    readonly EventWaitHandle openSignal;
    LyraelChatWindow chat;
    static readonly string profileRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LyraelDesktop");
    readonly Queue<string> activity = new Queue<string>();
    Uri server;
    bool? lastHealth;
    int checking;

    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length==2 && args[0]=="--apply-update")return LyraelUpdate.Apply(args[1]);
        if(args.Length==1 && args[0]=="--self-test"){
            return AppFor("lyrael-local:open-notepad")=="notepad.exe" &&
                   AppFor("lyrael-local:open-calculator")=="calc.exe" &&
                   AppFor("lyrael-local:open-notepad?file=x")==null &&
                   AppFor("lyrael-local:cmd.exe")==null &&
                   SafeOrigin("http://127.0.0.1:18063/gui/") &&
                   SafeOrigin(DefaultUrl) && !SafeOrigin("https://example.net/gui/") &&
                   !SafeOrigin("https://lyrael.example.ts.net/gui/..") &&
                   SafeOrigin("https://lyrael.example.ts.net/gui/") && LyraelUpdate.SelfTest() && WindowPlacement.SelfTest() ? 0 : 1;
        }
        SetCurrentProcessExplicitAppUserModelID("Kaindanin.LyraelDesktop");
        EmbeddedBrowser.Register();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(args.Length==1 && AppFor(args[0])!=null) return LocalAction(args[0],null) ? 0 : 2;
        if(args.Length!=0 && !(args.Length==1 && args[0]=="--tray")) return 2;
        bool first;
        using(var mutex=new Mutex(true,@"Local\LyraelDesktop_" + Environment.UserName,out first)){
            using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\LyraelDesktopOpen_"+Environment.UserName)){
                if(!first){if(args.Length==0)signal.Set();return 0;}
                using(var app=new LyraelDesktop(signal)){
                    if(args.Length==0)app.Open();
                    Application.Run(app);
                }
            }
        }
        return 0;
    }

    public LyraelDesktop(EventWaitHandle signal){
        openSignal=signal;
        server=Server();
        var menu=new ContextMenuStrip();
        menu.Items.Add("Abrir Malva",null,delegate {Open();});
        menu.Items.Add("Cambiar servidor…",null,delegate {Configure();});
        var updateMenu=new ToolStripMenuItem("Comprobar actualizaciones…");
        updateMenu.Click+=async delegate {
            updateMenu.Enabled=false;
            try { if(await LyraelUpdate.OfferAsync()) ExitThread(); }
            catch(System.Net.Http.HttpRequestException) {
                MessageBox.Show("No se pudo conectar con GitHub. Comprueba tu conexión y vuelve a intentarlo.","Malva");
            }
            catch(System.Threading.Tasks.TaskCanceledException) {
                MessageBox.Show("GitHub no respondió a tiempo. Prueba de nuevo en un momento.","Malva");
            }
            catch(Exception e) {MessageBox.Show("No se pudo actualizar: "+e.Message,"Malva");}
            finally { if(!updateMenu.IsDisposed)updateMenu.Enabled=true; }
        };
        menu.Items.Add(updateMenu);
        state=new ToolStripMenuItem("Comprobando conexión…"){Enabled=false};
        menu.Items.Add(state);
        menu.Items.Add("Actividad de este equipo",null,delegate{
            MessageBox.Show(activity.Count==0?"No hay actividad todavía.":String.Join(Environment.NewLine,activity.ToArray()),
                            "Malva",MessageBoxButtons.OK,MessageBoxIcon.Information);
        });
        autorun=new ToolStripMenuItem("Abrir la bandeja al iniciar Windows"){Checked=IsAutorun(),CheckOnClick=true};
        autorun.Click+=delegate {SetAutorun(autorun.Checked);};
        menu.Items.Add(autorun);
        local=new ToolStripMenuItem("Permitir acciones locales"){Checked=ActionsOn(),CheckOnClick=true};
        local.Click+=delegate {
            if(local.Checked && MessageBox.Show("Malva solo podrá abrir la Calculadora o el Bloc de notas y preguntará antes de abrirlos. ¿Activar?",
                "Acciones locales de Malva",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                local.Checked=false;
            using(var key=Registry.CurrentUser.CreateSubKey(Settings)) key.SetValue("LocalActions",local.Checked ? 1 : 0);
        };
        menu.Items.Add(local);
        menu.Items.Add("Abrir Bloc de notas",null,delegate {LocalAction("lyrael-local:open-notepad",this);});
        menu.Items.Add("Abrir Calculadora",null,delegate {LocalAction("lyrael-local:open-calculator",this);});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir de esta app",null,delegate {ExitThread();});
        tray=new NotifyIcon{Icon=SystemIcons.Application,Text="Malva",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=delegate {Open();};
        pulse=new System.Windows.Forms.Timer{Interval=15000};
        pulse.Tick+=delegate {Check();};
        pulse.Start();
        openPoll=new System.Windows.Forms.Timer{Interval=200};
        openPoll.Tick+=delegate{if(openSignal.WaitOne(0))Open();};
        openPoll.Start();
        CreateChat();
        Check();
    }

    async void CreateChat(){
        var next=new LyraelChatWindow(server,profileRoot,icon=>tray.Icon=icon,action=>LocalAction(action,this),
            setShortcutIcon: icon=>WindowsBrandIcon.Update(profileRoot,Application.ExecutablePath,icon));
        chat=next;
        await next.Initialize();
    }

    void Open(){
        try {if(chat==null)CreateChat();chat.Present();Record("Ventana de chat abierta.",false);}
        catch(Exception){MessageBox.Show("No pude abrir la ventana de Malva.", "Malva");}
    }
    internal static string AppFor(string intent){
        if(intent=="lyrael-local:open-notepad")return "notepad.exe";
        if(intent=="lyrael-local:open-calculator")return "calc.exe";
        return null;
    }
    static bool ActionsOn(){
        using(var key=Registry.CurrentUser.OpenSubKey(Settings))
            return key!=null && Object.Equals(key.GetValue("LocalActions",0),1);
    }
    static bool LocalAction(string intent,LyraelDesktop owner){
        string app=AppFor(intent);
        if(app==null) return false;
        if(!ActionsOn()){
            MessageBox.Show("Activa «Permitir acciones locales» desde el icono de Malva en este equipo.", "Malva");
            return false;
        }
        string label=app=="notepad.exe"?"Bloc de notas":"Calculadora";
        if(MessageBox.Show("¿Abrir " + label + " en este equipo?", "Confirmación local de Malva",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return false;
        try {
            string executable=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),app);
            if(!File.Exists(executable))throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(executable){UseShellExecute=true});
            if(owner!=null)owner.Record(label+" abierto.",true);
            return true;
        } catch(Exception){MessageBox.Show("Windows no pudo abrir " + label + ".", "Malva");return false;}
    }

    void Configure(){
        using(var form=new Form{Text="Servidor de Malva",ClientSize=new Size(500,125),
                   StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,
                   MaximizeBox=false,MinimizeBox=false}){
            var label=new Label{Text="Dirección completa de tu web de Malva (termina en /gui/):",
                                Location=new Point(12,12),AutoSize=true};
            var input=new TextBox{Text=server.AbsoluteUri,Location=new Point(12,40),Width=475};
            var ok=new Button{Text="Guardar",Location=new Point(321,78)};
            var cancel=new Button{Text="Cancelar",Location=new Point(408,78),DialogResult=DialogResult.Cancel};
            form.AcceptButton=ok;
            form.CancelButton=cancel;
            ok.Click+=delegate{
                string value=input.Text.Trim();
                if(!SafeOrigin(value)){
                    MessageBox.Show(form,"Usa HTTPS con tu dirección de Tailscale (.ts.net) o http://127.0.0.1:8001/gui/ en el servidor.","Malva");
                    return;
                }
                using(var key=Registry.CurrentUser.CreateSubKey(Settings))key.SetValue("Url",new Uri(value).AbsoluteUri);
                server=new Uri(value);
                lastHealth=null;
                form.DialogResult=DialogResult.OK;
            };
            form.Controls.AddRange(new Control[]{label,input,ok,cancel});
            var previous=chat;
            if(form.ShowDialog()==DialogResult.OK){
                bool wasVisible=previous!=null && previous.Visible;
                if(previous!=null)previous.ClosePermanently();
                WindowsBrandIcon.Update(profileRoot,Application.ExecutablePath,null);
                CreateChat();
                if(wasVisible)Open();
                Check();
            }
        }
    }

    static Uri Server(){
        using(var key=Registry.CurrentUser.OpenSubKey(Settings)){
            string value=key==null ? DefaultUrl : Convert.ToString(key.GetValue("Url",DefaultUrl));
            return new Uri(SafeOrigin(value)?value:DefaultUrl);
        }
    }
    static bool SafeOrigin(string value){
        Uri uri;
        if(!Uri.TryCreate(value,UriKind.Absolute,out uri) || uri.AbsolutePath!="/gui/" ||
           uri.UserInfo!="" || uri.Fragment!="" || uri.Query!="")return false;
        return (uri.Scheme=="https" && uri.Host.EndsWith(".ts.net",StringComparison.OrdinalIgnoreCase)) ||
               (uri.Scheme=="http" && uri.Host=="127.0.0.1" && (uri.Port==8001 || uri.Port==18063));
    }
    void Record(string message,bool balloon){
        if(activity.Count>=20) activity.Dequeue();
        activity.Enqueue(DateTime.Now.ToString("HH:mm")+"  "+message);
        if(balloon)tray.ShowBalloonTip(3000,"Malva",message,ToolTipIcon.Info);
    }
    async void Check(){
        if(Interlocked.Exchange(ref checking,1)!=0)return;
        bool online=false;
        try{
            using(var client=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(5)}){
                using(var response=await client.GetAsync(new Uri(server,"/health")))online=response.IsSuccessStatusCode;
            }
        }catch(Exception){}
        if(lastHealth!=online){
            state.Text=online?"Servidor conectado":"Servidor no accesible";
            Record(state.Text,lastHealth.HasValue);
            lastHealth=online;
        }
        Interlocked.Exchange(ref checking,0);
    }
    static bool IsAutorun(){
        using(var key=Registry.CurrentUser.OpenSubKey(RunKey))return key!=null&&key.GetValue("LyraelDesktop")!=null;
    }
    static void SetAutorun(bool yes){
        using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(yes)key.SetValue("LyraelDesktop","\"" + Application.ExecutablePath + "\" --tray");
            else key.DeleteValue("LyraelDesktop",false);
        }
    }
    protected override void ExitThreadCore(){
        openPoll.Stop();openPoll.Dispose();
        pulse.Stop();pulse.Dispose();
        if(chat!=null)chat.ClosePermanently();
        tray.Visible=false;tray.Dispose();
        base.ExitThreadCore();
    }
}
