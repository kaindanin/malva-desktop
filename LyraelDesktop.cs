using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class LyraelDesktop : ApplicationContext
{
    const string Settings = @"Software\LyraelDesktop";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DefaultUrl = "http://127.0.0.1:8001/gui/";
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem state, autorun, local;
    readonly System.Windows.Forms.Timer pulse;
    readonly Queue<string> activity = new Queue<string>();
    Uri server;
    bool? lastHealth;
    int checking;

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
                   SafeOrigin("https://lyrael.example.ts.net/gui/") && LyraelUpdate.SelfTest() ? 0 : 1;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(args.Length==1 && AppFor(args[0])!=null) return LocalAction(args[0],null) ? 0 : 2;
        if(args.Length!=0 && !(args.Length==1 && args[0]=="--tray")) return 2;
        bool first;
        using(var mutex=new Mutex(true,@"Local\LyraelDesktop_" + Environment.UserName,out first)){
            if(!first){ if(args.Length==0) OpenWindow(Server()); return 0; }
            using(var app=new LyraelDesktop()){
                if(args.Length==0) app.Open();
                Application.Run(app);
            }
        }
        return 0;
    }

    public LyraelDesktop(){
        server=Server();
        var menu=new ContextMenuStrip();
        menu.Items.Add("Abrir Lyrael",null,delegate {Open();});
        menu.Items.Add("Cambiar servidor.",null,delegate {Configure();});
        var updateMenu=new ToolStripMenuItem("Comprobar actualizaciones.");
        updateMenu.Click+=async delegate {
            updateMenu.Enabled=false;
            try { if(await LyraelUpdate.OfferAsync()) ExitThread(); }
            catch(Exception e) {MessageBox.Show("No se pudo actualizar: "+e.Message,"Lyrael Desktop");}
            finally { if(!updateMenu.IsDisposed)updateMenu.Enabled=true; }
        };
        menu.Items.Add(updateMenu);
        state=new ToolStripMenuItem("Comprobando conexi�n."){Enabled=false};
        menu.Items.Add(state);
        menu.Items.Add("Actividad de este equipo",null,delegate{
            MessageBox.Show(activity.Count==0?"No hay actividad todav�a.":String.Join(Environment.NewLine,activity.ToArray()),
                            "Lyrael",MessageBoxButtons.OK,MessageBoxIcon.Information);
        });
        autorun=new ToolStripMenuItem("Abrir la bandeja al iniciar Windows"){Checked=IsAutorun(),CheckOnClick=true};
        autorun.Click+=delegate {SetAutorun(autorun.Checked);};
        menu.Items.Add(autorun);
        local=new ToolStripMenuItem("Permitir acciones locales"){Checked=ActionsOn(),CheckOnClick=true};
        local.Click+=delegate {
            if(local.Checked && MessageBox.Show("Lyrael solo podr� abrir la Calculadora o el Bloc de notas y preguntar� antes de abrirlos. �Activar?",
                "Acciones locales de Lyrael",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                local.Checked=false;
            using(var key=Registry.CurrentUser.CreateSubKey(Settings)) key.SetValue("LocalActions",local.Checked ? 1 : 0);
        };
        menu.Items.Add(local);
        menu.Items.Add("Abrir Bloc de notas",null,delegate {LocalAction("lyrael-local:open-notepad",this);});
        menu.Items.Add("Abrir Calculadora",null,delegate {LocalAction("lyrael-local:open-calculator",this);});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir de esta app",null,delegate {ExitThread();});
        tray=new NotifyIcon{Icon=SystemIcons.Application,Text="Lyrael Desktop",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=delegate {Open();};
        pulse=new System.Windows.Forms.Timer{Interval=15000};
        pulse.Tick+=delegate {Check();};
        pulse.Start();
        Check();
    }

    void Open(){
        try {OpenWindow(server); Record("Ventana de chat abierta.",false);}
        catch(Exception){MessageBox.Show("No pude abrir la ventana de Lyrael.", "Lyrael");}
    }
    static string AppFor(string intent){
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
            MessageBox.Show("Activa �Permitir acciones locales� desde el icono de Lyrael en este equipo.", "Lyrael");
            return false;
        }
        string label=app=="notepad.exe"?"Bloc de notas":"Calculadora";
        if(MessageBox.Show("�Abrir " + label + " en este equipo?", "Confirmaci�n local de Lyrael",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return false;
        try {
            string executable=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),app);
            if(!File.Exists(executable))throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(executable){UseShellExecute=true});
            if(owner!=null)owner.Record(label+" abierto.",true);
            return true;
        } catch(Exception){MessageBox.Show("Windows no pudo abrir " + label + ".", "Lyrael");return false;}
    }

    void Configure(){
        using(var form=new Form{Text="Servidor de Lyrael",ClientSize=new Size(500,125),
                   StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,
                   MaximizeBox=false,MinimizeBox=false}){
            var label=new Label{Text="Direcci�n completa de tu web de Lyrael (termina en /gui/):",
                                Location=new Point(12,12),AutoSize=true};
            var input=new TextBox{Text=server.AbsoluteUri,Location=new Point(12,40),Width=475};
            var ok=new Button{Text="Guardar",Location=new Point(321,78)};
            var cancel=new Button{Text="Cancelar",Location=new Point(408,78),DialogResult=DialogResult.Cancel};
            form.AcceptButton=ok;
            form.CancelButton=cancel;
            ok.Click+=delegate{
                string value=input.Text.Trim();
                if(!SafeOrigin(value)){
                    MessageBox.Show(form,"Usa HTTPS con tu direcci�n de Tailscale (.ts.net) o http://127.0.0.1:8001/gui/ en el servidor.","Lyrael Desktop");
                    return;
                }
                using(var key=Registry.CurrentUser.CreateSubKey(Settings))key.SetValue("Url",new Uri(value).AbsoluteUri);
                server=new Uri(value);
                lastHealth=null;
                form.DialogResult=DialogResult.OK;
            };
            form.Controls.AddRange(new Control[]{label,input,ok,cancel});
            if(form.ShowDialog()==DialogResult.OK)Check();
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
    static void OpenWindow(Uri origin){
        string url=origin.AbsoluteUri+"?desktop=1";
        string[] candidates={
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),@"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Microsoft\Edge\Application\msedge.exe")
        };
        foreach (string edge in candidates)
            if(File.Exists(edge)){Process.Start(new ProcessStartInfo(edge,"--app="+url+" --no-first-run"){UseShellExecute=false});return;}
        Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
    }
    void Record(string message,bool balloon){
        if(activity.Count>=20) activity.Dequeue();
        activity.Enqueue(DateTime.Now.ToString("HH:mm")+"  "+message);
        if(balloon)tray.ShowBalloonTip(3000,"Lyrael",message,ToolTipIcon.Info);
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
    protected override void ExitThreadCore(){pulse.Stop();tray.Visible=false;tray.Dispose();pulse.Dispose();base.ExitThreadCore();}
}
