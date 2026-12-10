using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class DesktopSettingsDialog : Form
{
    readonly Func<DesktopRequest,Task<DesktopResult>> dispatch;
    readonly Label server,status,version,notice;
    readonly CheckBox startup,localActions;
    readonly TextBox activity;
    readonly Button configure,update;
    readonly Timer monitor;
    bool running;

    internal DesktopSettingsDialog(Func<DesktopRequest,Task<DesktopResult>> dispatch)
    {
        this.dispatch=dispatch;
        Text="Ajustes de escritorio de Malva";
        AutoScaleMode=AutoScaleMode.Font;
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
        ClientSize=new Size(500,350);

        var rows=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=11,AutoScroll=true};
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<8;i++)rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(rows);

        server=Info(rows,"DesktopServer",0);
        status=Info(rows,"DesktopStatus",1);
        version=Info(rows,"DesktopVersion",2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Margin=new Padding(0,6,0,6)};
        configure=new Button{Name="ConfigureServer",Text="Cambiar servidor",AutoSize=true};
        update=new Button{Name="CheckForUpdate",Text="Comprobar actualizaciones",AutoSize=true};
        actions.Controls.AddRange(new Control[]{configure,update});
        rows.Controls.Add(actions,0,3);
        startup=new CheckBox{Name="StartWithWindows",Text="Abrir Malva al iniciar sesión en Windows",AutoSize=true,Enabled=false};
        localActions=new CheckBox{Name="AllowLocalActions",Text="Permitir acciones locales",AutoSize=true,Enabled=false};
        rows.Controls.Add(startup,0,4);rows.Controls.Add(localActions,0,5);
        var activityLabel=Info(rows,"ActivityLabel",7);activityLabel.Text="Actividad de este equipo";
        activity=new TextBox{Name="DesktopActivity",AccessibleName=activityLabel.Text,Dock=DockStyle.Fill,ReadOnly=true,
            ScrollBars=ScrollBars.Vertical,Multiline=true,TabStop=true};
        rows.Controls.Add(activity,0,8);
        notice=Info(rows,"DesktopNotice",9);
        notice.AccessibleRole=AccessibleRole.StatusBar;
        var close=new Button{Name="CloseDesktopSettings",Text="Cerrar",AutoSize=true,Anchor=AnchorStyles.Right,DialogResult=DialogResult.Cancel};
        rows.Controls.Add(close,0,10);CancelButton=close;
        close.Click+=delegate{Close();};

        configure.Click+=async delegate{await Send("configure");};
        update.Click+=async delegate{await Send("checkUpdate");};
        startup.Click+=async delegate{await Send("setStartup",startup.Checked);};
        localActions.Click+=async delegate{await Send("setLocalActions",localActions.Checked);};
        monitor=new Timer{Interval=2000};
        monitor.Tick+=async delegate{await Send("get");};
        Shown+=async delegate{await Send("get");if(!IsDisposed)monitor.Start();};
    }

    static Label Info(TableLayoutPanel rows,string name,int row)
    {
        var label=new Label{Name=name,AutoSize=true,MaximumSize=new Size(460,0),Margin=new Padding(3,3,3,3)};
        rows.Controls.Add(label,0,row);return label;
    }

    async Task Send(string action,bool value=false)
    {
        if(running || IsDisposed)return;
        running=true;
        var interactive=action!="get";
        if(interactive){
            notice.Text=action=="checkUpdate"?"Consultando GitHub…":"";
            SetControls(false);
        }
        try{
            var reply=await dispatch(new DesktopRequest{Id=Guid.NewGuid().ToString("N"),Action=action,Value=value});
            if(IsDisposed)return;
            if(reply!=null && reply.state!=null)RenderState(reply.state);
            if(interactive)notice.Text=reply==null?"La operación no respondió.":(reply.error??"");
        }catch(Exception){if(!IsDisposed)notice.Text="No se pudo completar esa acción de escritorio.";}
        finally{
            running=false;
            if(!IsDisposed)SetControls(true);
        }
    }

    void SetControls(bool enabled)
    {
        configure.Enabled=update.Enabled=startup.Enabled=localActions.Enabled=enabled;
    }

    void RenderState(DesktopState state)
    {
        server.Text="Servidor: "+state.server;
        status.Text="Conexión: "+(state.status=="online"?"Conectado":state.status=="offline"?"No accesible":"Comprobando…");
        version.Text="Versión: "+state.version;
        startup.Checked=state.startup;localActions.Checked=state.localActions;
        var next=state.activity!=null && state.activity.Length>0?String.Join(Environment.NewLine,state.activity):"No hay actividad todavía.";
        if(activity.Text!=next)activity.Text=next;
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && monitor!=null){monitor.Stop();monitor.Dispose();}
        base.Dispose(disposing);
    }
}
