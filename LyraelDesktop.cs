using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class LyraelDesktop : ApplicationContext
{
    internal const string Settings = @"Software\LyraelDesktop";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DefaultUrl = "http://127.0.0.1:8001/gui/";
    readonly NotifyIcon tray;
    readonly DesktopTrayMenu menu;
    readonly System.Windows.Forms.Timer pulse, openPoll;
    readonly EventWaitHandle openSignal,configureSignal;
    LyraelChatWindow chat;
    DesktopSettingsDialog desktopSettings;
    static readonly string profileRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LyraelDesktop");
    const string LastMemoryVoteRevision="LastMemoryVoteRevision";
    readonly Stopwatch notificationClock=Stopwatch.StartNew();
    readonly MemoryVoteNotice memoryVotes=new MemoryVoteNotice();
    readonly MemoryVoteNotice chatNotices=new MemoryVoteNotice(TimeSpan.FromSeconds(8));
    ChatNoticePopup chatPopup;
    TimeSpan? voteBalloon;
    readonly Queue<string> activity = new Queue<string>();
    Uri server;
    readonly ServerReachability reachability=new ServerReachability();
    int checking;
    bool configuring,updating,showingConsent,disposed;
    string savedPalette;

    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    [STAThread]
    static int Main(string[] args)
    {
        if((args.Length==5 || (args.Length==6 && args[5]=="--tray")) && args[0]=="--apply-msi-update")
            return MsiDesktopUpdate.Apply(args[1],args[2],args[3],args[4],args.Length==6);
#if SETUP_QA
        if(args.Length==1 && args[0]=="--qa-prune" && MsiDesktopUpdate.IsMsiLocation(Application.ExecutablePath)){
            MsiDesktopUpdate.PruneFinished();return 0;
        }
        if(args.Length==4 && args[0]=="--qa-start-msi" && MsiDesktopUpdate.IsMsiLocation(Application.ExecutablePath)){
            string stage=MsiDesktopUpdate.CreateStage();
            string candidate=Path.Combine(stage,MsiDesktopUpdate.InstallerFile);
            var version=Version.Parse(args[2]);
            try{
                File.Copy(args[1],candidate);
                MsiDesktopUpdate.Prepare(candidate,version,args[3]);
            }catch{
                MsiDesktopUpdate.Cleanup(stage);return 1;
            }
            return MsiDesktopUpdate.HandOff(stage,version,args[3],false)?0:2;
        }
#endif
        if((args.Length==2 || (args.Length==3 && args[2]=="--tray")) && args[0]=="--apply-update")
            return LyraelUpdate.Apply(args[1],args.Length==3);
        if(args.Length==1 && args[0]=="--self-test"){
            return AppFor("lyrael-local:open-notepad")=="notepad.exe" &&
                   AppFor("lyrael-local:open-calculator")=="calc.exe" &&
                   AppFor("lyrael-local:open-notepad?file=x")==null &&
                   AppFor("lyrael-local:cmd.exe")==null &&
                   SafeOrigin("http://127.0.0.1:18063/gui/") &&
                   SafeOrigin(DefaultUrl) && !SafeOrigin("https://example.net/gui/") &&
                   !SafeOrigin("https://lyrael.example.ts.net/gui/..") &&
                   SafeOrigin("https://lyrael.example.ts.net/gui/") && LyraelUpdate.SelfTest() && WindowPlacement.SelfTest() && MemoryVoteNotice.SelfTest() && ChatNotice.SelfTest() && ServerReachability.SelfTest() && LocalActionConsent.SelfTest() ? 0 : 1;
        }
        SetCurrentProcessExplicitAppUserModelID("Kaindanin.LyraelDesktop");
        EmbeddedBrowser.Register();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(args.Length==1 && AppFor(args[0])!=null) return LocalAction(args[0],null) ? 0 : 2;
        bool configure=args.Length==1 && args[0]=="--configure";
        if(args.Length!=0 && !configure && !(args.Length==1 && args[0]=="--tray")) return 2;
        bool first;
        using(var mutex=new Mutex(true,MsiDesktopUpdate.DesktopMutexName,out first)){
            using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\LyraelDesktopOpen_"+Environment.UserName))
            using(var settingsSignal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\LyraelDesktopConfigure_"+Environment.UserName)){
                if(!first){if(configure)settingsSignal.Set();else if(args.Length==0)signal.Set();return 0;}
                MsiDesktopUpdate.PruneFinished();
                using(var app=new LyraelDesktop(signal,settingsSignal)){
                    if(args.Length==0)app.Open();
                    if(configure)app.Configure();
                    Application.Run(app);
                }
            }
        }
        return 0;
    }

    public LyraelDesktop(EventWaitHandle signal,EventWaitHandle settingsSignal){
        openSignal=signal;configureSignal=settingsSignal;
        server=Server();
        menu=new DesktopTrayMenu(ExitThread);
        using(var key=Registry.CurrentUser.OpenSubKey(Settings)){
            savedPalette=key==null?null:key.GetValue("DesktopThemePalette") as string;
            if(key!=null)memoryVotes.Remember(key.GetValue(LastMemoryVoteRevision) as string);
        }
        menu.UsePalette(TrayPalette.Decode(savedPalette));
        tray=new NotifyIcon{Icon=SystemIcons.Application,Text="Malva",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=delegate {Open();};
        tray.BalloonTipClicked+=delegate{
            bool openVotes=voteBalloon.HasValue && notificationClock.Elapsed-voteBalloon.Value<TimeSpan.FromMinutes(2);
            voteBalloon=null;
            Open(openVotes);
        };
        pulse=new System.Windows.Forms.Timer{Interval=15000};
        pulse.Tick+=delegate {if(chat!=null)chat.PollChatNotices();Check();};
        pulse.Start();
        openPoll=new System.Windows.Forms.Timer{Interval=200};
        openPoll.Tick+=delegate{if(openSignal.WaitOne(0))Open();if(configureSignal.WaitOne(0))Configure();};
        openPoll.Start();
        CreateChat();
        Check();
    }

    async void CreateChat(){
        var next=new LyraelChatWindow(server,profileRoot,icon=>tray.Icon=icon,action=>LocalAction(action,this),
            setShortcutIcon: icon=>WindowsBrandIcon.Update(profileRoot,Application.ExecutablePath,icon),
            desktop:HandleDesktop,recover:Configure,showDesktopSettings:OpenDesktopSettings,
            onClickedLocal:action=>LocalAction(action,this,true));
        chat=next;
        if(next.Icon!=null)tray.Icon=next.Icon;
        next.UsePalette(TrayPalette.Decode(savedPalette));
        await next.Initialize();
    }

    void Open(bool openVotes=false){
        if(disposed)return;
        try{
            if(chat==null)CreateChat();
            if(openVotes)chat.PresentMemoryVotes();else chat.Present();
            Record("Ventana de chat abierta.",false);
        }catch(Exception){MessageBox.Show("No pude abrir la ventana de Malva.", "Malva");}
    }
    void OpenDesktopSettings()
    {
        if(disposed)return;
        if(desktopSettings!=null && !desktopSettings.IsDisposed){desktopSettings.Activate();return;}
        var dialog=new DesktopSettingsDialog(HandleDesktop);
        desktopSettings=dialog;
        dialog.FormClosed+=delegate{if(desktopSettings==dialog)desktopSettings=null;};
        dialog.Show();
    }

    IWin32Window SettingsOwner()
    {
        if(desktopSettings!=null && !desktopSettings.IsDisposed && desktopSettings.Visible)return desktopSettings;
        return chat!=null && chat.Visible?chat:null;
    }

    static string DesktopVersion(){return typeof(LyraelDesktop).Assembly.GetName().Version.ToString(3);}

    internal static DesktopResult ReadUpdateStatus(string id)
    {return new DesktopResult{id=id,ok=true,version=DesktopVersion()};}

    internal async Task<DesktopResult> HandleDesktop(DesktopRequest request)
    {
        if(request.Action=="getUpdateStatus")return ReadUpdateStatus(request.Id);
        if(request.Action==MemoryVoteNotice.Action)return NotifyMemoryVotes(request);
        if(request.Action==ChatNotice.Action)return NotifyChatMessage(request);
        string error=null;
        try{
            switch(request.Action){
                case "get":break;
                case "theme":
                    var encoded=request.Palette.Encode();
                    if(encoded!=savedPalette){
                        menu.UsePalette(request.Palette);
                        using(var key=Registry.CurrentUser.CreateSubKey(Settings))key.SetValue("DesktopThemePalette",encoded);
                        savedPalette=encoded;
                    }
                    break;
                case "configure":
                    if(configuring || updating || showingConsent){error="Termina primero la otra operación de escritorio.";break;}
                    Configure();
                    break;
                case "checkUpdate":
                case "installClickedUpdate":
                    if(request.Action=="installClickedUpdate" && String.IsNullOrEmpty(request.Revision))break;
                    if(updating || configuring || showingConsent){error="Ya hay una operación de escritorio en curso.";break;}
                    updating=true;
                    try{
                        if(await LyraelUpdate.OfferAsync(SettingsOwner(),()=>chat==null || chat.StartHiddenAfterUpdate,
                            request.Action=="installClickedUpdate"?request.Revision:null)){
                            // Apply waits for this process to exit before opening the new window.
                            if(chat!=null)chat.SavePosition();
                            ExitThread();
                            break;
                        }
                    }catch(System.Net.Http.HttpRequestException){
                        error="No se pudo conectar con GitHub. Comprueba tu conexión y vuelve a intentarlo.";
                    }catch(TaskCanceledException){
                        error="GitHub no respondió a tiempo. Prueba de nuevo en un momento.";
                    }catch(InvalidDataException e){
                        error=e.Message;
                    }catch(Exception){
                        error="No se pudo completar la comprobación de actualizaciones.";
                    }finally{updating=false;}
                    break;
                case "setStartup":
                    if(showingConsent || configuring || updating){error="Termina primero la otra operación de escritorio.";break;}
                    if(request.Value && !IsAutorun() && !Confirm("¿Abrir Malva al iniciar sesión en Windows?","Arranque de Malva")){
                        error="No se ha cambiado el arranque con Windows.";break;
                    }
                    SetAutorun(request.Value);
                    break;
                case "setLocalActions":
                case LocalActionConsent.SetMode:
                    if(showingConsent || configuring || updating){error="Termina primero la otra operación de escritorio.";break;}
                    var nextMode=request.Action==LocalActionConsent.SetMode ? request.LocalMode :
                        (request.Value ? LocalActionMode.Ask : LocalActionMode.Disabled);
                    var question=nextMode==LocalActionMode.Direct ?
                        "¿Abrir la Calculadora o el Bloc de notas sin volver a preguntar al pulsar su botón en el chat de Malva?\n\nSolo se aplica a este equipo y nunca al enviar un mensaje." :
                        "¿Permitir que Malva pida confirmación antes de abrir la Calculadora o el Bloc de notas en este equipo?";
                    if(!LocalActionConsent.TryChange(ReadLocalMode(),nextMode,
                        ()=>Confirm(question,"Acciones locales de Malva"),SaveLocalMode))
                        error="No se ha cambiado el permiso de acciones locales.";
                    break;
            }
        }catch(Exception){error="No se pudo completar esa acción de escritorio.";}
        return new DesktopResult{id=request.Id,ok=error==null,state=request.Action=="theme"?null:State(),error=error};
    }

    DesktopResult NotifyMemoryVotes(DesktopRequest request)
    {
        var result=new DesktopResult{id=request.Id,ok=false};
        if(disposed)return result;
        var now=notificationClock.Elapsed;
        var decision=memoryVotes.Decide(request.Revision,now);
        if(decision==MemoryVoteDecision.Invalid)return result;
        if(decision==MemoryVoteDecision.RateLimited){
            result.error=MemoryVoteNotice.RateLimitError;
            return result;
        }
        if(decision==MemoryVoteDecision.Show){
            if(!ChatNotice.InteractiveDesktop())return result;
            if(chatPopup!=null)chatPopup.Close();
            ChatNoticePopup shown=null;
            string message=MemoryVoteNotice.Message(request.Revision);
            try{
                shown=new ChatNoticePopup(chat==null?null:chat.NoticePortrait(),"M",menu.Palette,
                    ()=>Open(true),MemoryVoteNotice.Title,null,message);
                shown.FormClosed+=delegate{if(chatPopup==shown)chatPopup=null;};
                chatPopup=shown;
                shown.Present();
            }catch(Exception){
                if(shown!=null)shown.Dispose();
                chatPopup=null;
                try{
                    tray.ShowBalloonTip(5000,MemoryVoteNotice.Title,message,ToolTipIcon.Info);
                    voteBalloon=now;
                }catch(InvalidOperationException){return result;}
            }
            memoryVotes.Shown(request.Revision,now);
            // The on-screen message is fixed and only one opaque value survives a restart.
            try{
                using(var key=Registry.CurrentUser.CreateSubKey(Settings))key.SetValue(LastMemoryVoteRevision,request.Revision);
            }catch(Exception){}
        }
        result.ok=true;
        return result;
    }

    DesktopResult NotifyChatMessage(DesktopRequest request)
    {
        var result=new DesktopResult{id=request.Id,ok=false};
        if(disposed || chat==null || !MemoryVoteNotice.ValidRevision(request.Revision))return result;
        if(request.CurrentChat && chat.IsForegroundChat()){
            chatNotices.Remember(request.Revision);
            result.ok=true;
            return result;
        }
        var now=notificationClock.Elapsed;
        var decision=chatNotices.Decide(request.Revision,now);
        if(decision==MemoryVoteDecision.Duplicate){result.ok=true;return result;}
        if(decision==MemoryVoteDecision.RateLimited){result.error=ChatNotice.RateLimitError;return result;}
        if(decision!=MemoryVoteDecision.Show)return result;
        if(!ChatNotice.InteractiveDesktop()){result.error=ChatNotice.UnavailableError;return result;}

        if(chatPopup!=null)chatPopup.Close();
        ChatNoticePopup shown=null;
        try{
            shown=new ChatNoticePopup(request.Avatar,request.Initials,menu.Palette,()=>Open(),request.ChatTitle,request.Sender,request.Preview);
            shown.FormClosed+=delegate{if(chatPopup==shown)chatPopup=null;};
            chatPopup=shown;
            shown.Present();
        }catch(Exception){
            if(shown!=null)shown.Dispose();
            chatPopup=null;
            // Last resort: a generic native alert, without the speaker's photo.
            try{
                voteBalloon=null;
                tray.ShowBalloonTip(5000,ChatNotice.Title,ChatNotice.Body,ToolTipIcon.Info);
            }catch(InvalidOperationException){result.error=ChatNotice.UnavailableError;return result;}
        }
        chatNotices.Shown(request.Revision,now);
        result.ok=true;
        return result;
    }

    bool Confirm(string message,string caption)
    {
        showingConsent=true;
        try{
            return MessageBox.Show(SettingsOwner(),message,caption,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }finally{showingConsent=false;}
    }

    DesktopState State()
    {
        var localMode=ReadLocalMode();
        return new DesktopState{server=server.AbsoluteUri,status=reachability.Status,
            version=DesktopVersion(),startup=IsAutorun(),localActions=localMode!=LocalActionMode.Disabled,
            localActionMode=LocalActionConsent.Name(localMode),activity=activity.ToArray()};
    }

    internal static string AppFor(string intent){
        if(intent=="lyrael-local:open-notepad")return "notepad.exe";
        if(intent=="lyrael-local:open-calculator")return "calc.exe";
        return null;
    }
    static LocalActionMode ReadLocalMode(){
        using(var key=Registry.CurrentUser.OpenSubKey(Settings))
            return LocalActionConsent.FromStored(key==null?null:key.GetValue(LocalActionConsent.RegistryName));
    }
    static void SaveLocalMode(LocalActionMode mode){
        using(var key=Registry.CurrentUser.CreateSubKey(Settings))
            key.SetValue(LocalActionConsent.RegistryName,(int)mode,RegistryValueKind.DWord);
    }
    static bool LocalAction(string intent,LyraelDesktop owner,bool clicked=false){
        string app=AppFor(intent);
        if(app==null || (owner!=null && (owner.disposed || owner.showingConsent || owner.configuring || owner.updating)))return false;
        string label=app=="notepad.exe"?"Bloc de notas":"Calculadora";
        try {
            var mode=ReadLocalMode();
            if(mode==LocalActionMode.Disabled){
                MessageBox.Show(owner==null?null:owner.SettingsOwner(),
                    "Las acciones locales están desactivadas. Puedes activarlas en Configuración → General → Aplicación de escritorio.", "Malva");
                return false;
            }
            const string caption="Confirmación local de Malva";
            string question="¿Abrir " + label + " en este equipo?";
            return LocalActionConsent.Open(mode,clicked,
                ()=>owner!=null ? owner.Confirm(question,caption) :
                    MessageBox.Show(question,caption,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2)==DialogResult.Yes,
                ()=>{
                    string executable=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),app);
                    if(!File.Exists(executable))throw new FileNotFoundException();
                    Process.Start(new ProcessStartInfo(executable){UseShellExecute=true});
                    if(owner!=null)owner.Record(label+" abierto.",true);
                    return true;
                });
        } catch(Exception){MessageBox.Show("Windows no pudo abrir " + label + ".", "Malva");return false;}
    }

    void Configure(){
        if(configuring || showingConsent || updating || disposed)return;
        configuring=true;
        try{ShowConfiguration();}finally{configuring=false;}
    }

    void ShowConfiguration(){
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
                var next=new Uri(value);
                if(String.Equals(server.AbsoluteUri,next.AbsoluteUri,StringComparison.Ordinal)){
                    form.DialogResult=DialogResult.Cancel;return;
                }
                if(MessageBox.Show(form,"¿Cambiar el servidor de Malva a "+next.AbsoluteUri+"?\n\nLa aplicación abrirá el nuevo servidor y cerrará la vista anterior.",
                    "Confirmar cambio de servidor",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                using(var key=Registry.CurrentUser.CreateSubKey(Settings))key.SetValue("Url",next.AbsoluteUri);
                server=next;
                voteBalloon=null;
                if(chatPopup!=null)chatPopup.Close();
                reachability.Reset();
                form.DialogResult=DialogResult.OK;
            };
            form.Controls.AddRange(new Control[]{label,input,ok,cancel});
            var previous=chat;
            if(form.ShowDialog(SettingsOwner())==DialogResult.OK){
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
        if(balloon){
            voteBalloon=null;
            tray.ShowBalloonTip(3000,"Malva",message,ToolTipIcon.Info);
        }
    }
    async void Check(){
        if(Interlocked.Exchange(ref checking,1)!=0)return;
        var checkedServer=server;
        bool online=await ServerReachability.ProbeAsync(checkedServer);
        Interlocked.Exchange(ref checking,0);
        if(disposed)return;
        if(checkedServer!=server){Check();return;}
        bool previouslyKnown=reachability.Stable.HasValue;
        if(reachability.Observe(online))
            Record(online?"Web de Malva accesible":"No se puede acceder a la web de Malva",previouslyKnown);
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
        if(disposed)return;
        disposed=true;
        openPoll.Stop();openPoll.Dispose();
        pulse.Stop();pulse.Dispose();
        if(desktopSettings!=null)desktopSettings.Close();
        if(chatPopup!=null)chatPopup.Close();
        if(chat!=null)chat.ClosePermanently();
        tray.Visible=false;tray.Dispose();menu.Dispose();
        base.ExitThreadCore();
    }
}
