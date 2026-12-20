using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class MsiDesktopUpdate
{
#if SETUP_QA
    const string ProgramFolder="Malva-Setup-QA", RegistryMarker="LyraelDesktopSetupQA";
    const string UpgradeCode="{9718B09D-ABDB-42B9-B329-9CB32D2C821D}";
    internal const string AssetPrefix="Malva-Setup-QA-";
#else
    const string ProgramFolder="Malva", RegistryMarker="LyraelDesktop";
    const string UpgradeCode="{57BB8F23-E480-4C79-8F31-CE868966DAFD}";
    internal const string AssetPrefix="Malva-Setup-";
#endif
    internal const string InstallerFile="candidate.msi";
    internal const int MaxDownload=96*1024*1024;
    static readonly Regex StageName=new Regex(@"^malva-msi-[a-f0-9]{32}\z",RegexOptions.CultureInvariant);
    static readonly Regex Digest=new Regex(@"^[a-f0-9]{64}\z",RegexOptions.CultureInvariant);
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static readonly string DesktopMutexName=@"Local\"+RegistryMarker+"_"+Environment.UserName;
    internal static readonly string Target=Path.Combine(Local,"Programs",ProgramFolder,"MalvaDesktop.exe");
    static readonly string Updates=Path.Combine(Local,RegistryMarker,"MsiUpdates");

    internal static bool IsMsiLocation(string exe)
    {
        if(!SamePath(exe,Target))return false;
        using(var key=Registry.CurrentUser.OpenSubKey(@"Software\"+RegistryMarker+@"\Installer"))
            return key!=null && SamePath(key.GetValue("Location") as string,Path.GetDirectoryName(Target))
                && object.Equals(key.GetValue("ClientInstalled"),1);
    }

    internal static bool IsMsiChannel(string exe)
    {return SamePath(exe,Target) && (IsMsiLocation(exe) || RelatedProduct()!=null);}

    internal static bool NeedsRepair(Version installed)
    {return IsMsiLocation(Target) && (!CompleteInstall(installed) || RelatedProduct()!=installed);}

    internal static string CreateStage()
    {
        EnsureDirectory(Path.GetDirectoryName(Updates));
        EnsureDirectory(Updates);
        string stage=Path.Combine(Updates,"malva-msi-"+Guid.NewGuid().ToString("N"));
        EnsureDirectory(stage);
        return stage;
    }
    static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if(!Plain(path,true))throw new IOException("La carpeta de actualización no es local.");
    }

    internal static void Prepare(string candidate,Version version,string hash)
    {
        if(!ManagedTarget())throw new IOException("No se encontró la instalación MSI de este usuario.");
        if(version<RelatedProduct())throw new IOException("No se puede instalar una versión anterior.");
        using(var file=OpenAndVerify(candidate,hash)) ConfirmPackage(candidate,version);
    }

    internal static bool HandOff(string stage,Version version,string hash,bool tray)
    {
        string helper=Path.Combine(stage,"msi-apply.exe");
        File.Copy(Target,helper);
        using(var parent=Process.GetCurrentProcess())
        using(var child=Process.Start(new ProcessStartInfo(helper,"--apply-msi-update "+
            parent.Id.ToString(CultureInfo.InvariantCulture)+" "+
            parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)+" "+version.ToString(3)+" "+hash+
            (tray?" --tray":"")){UseShellExecute=false,CreateNoWindow=true})){
            if(child==null)throw new IOException("No se inició el instalador local.");
            return true;
        }
    }

    internal static int Apply(string pidText,string startedText,string versionText,string hash,bool tray)
    {
        string helper=Application.ExecutablePath,stage=Path.GetDirectoryName(helper);
        Version expected;int pid;long started;
        if(!StageName.IsMatch(Path.GetFileName(stage)??"") || Path.GetFileName(helper)!="msi-apply.exe" ||
           !SamePath(Path.GetDirectoryName(stage),Updates) || !Plain(Path.GetDirectoryName(Updates),true) ||
           !Plain(Updates,true) || !Plain(stage,true) || !Plain(helper,false) ||
           !Int32.TryParse(pidText,NumberStyles.None,CultureInfo.InvariantCulture,out pid) || pid<=0 ||
           !Int64.TryParse(startedText,NumberStyles.None,CultureInfo.InvariantCulture,out started) || started<=0 ||
           !Version.TryParse(versionText,out expected) || !MsiVersion(expected) || !Digest.IsMatch(hash??""))return 2;
        try{
            string candidate=Path.Combine(stage,InstallerFile);
            using(var file=OpenAndVerify(candidate,hash)){
                if(!ManagedTarget())throw new IOException("La instalación MSI no pertenece a esta cuenta.");
                var code=ConfirmPackage(candidate,expected);
                if(!AwaitParent(pid,started))throw new IOException("La aplicación en uso no se cerró.");
                using(var desktop=new Mutex(false,DesktopMutexName)){
                    bool held;
                    try{held=desktop.WaitOne(0);}catch(AbandonedMutexException){held=true;}
                    if(!held)throw new IOException("Malva volvió a abrirse antes de instalar.");
                    try{
                        if(!ManagedTarget())throw new IOException("La instalación cambió durante la comprobación.");
                        var now=FileVersion(Target);
                        if(now==null || expected<now || expected<RelatedProduct())
                            throw new IOException("No se puede instalar una versión anterior.");
                        bool repair=InstalledPerUser(code,"VersionString")==expected.ToString(3);
                        if(now==expected && !NeedsRepair(now))throw new IOException("La versión ya está instalada.");
                        int result=Install(candidate,repair);
                        if(result==3010 || result==1641){
                            Report("Windows indica que necesita reiniciarse para terminar. Malva no iniciará un reinicio.");
                            return 3;
                        }
                        if(result!=0){
                            Report(result==1618?"Windows Installer está ocupado. Vuelve a abrir Malva e inténtalo después."
                                               :"No se completó el instalador de Malva (código "+result+").");
                            return 4;
                        }
                        if(InstalledPerUser(code,"VersionString")!=expected.ToString(3) ||
                           !IsMsiLocation(Target) || !CompleteInstall(expected))
                            throw new IOException("Windows no confirmó todos los componentes de la versión esperada.");
                    }finally{desktop.ReleaseMutex();}
                }
            }
#if SETUP_QA
            var startArgs="--self-test";
#else
            var startArgs=tray?"--tray":"";
#endif
            using(var launched=Process.Start(new ProcessStartInfo(Target,startArgs){UseShellExecute=false})){
                if(launched==null)throw new IOException("Malva se actualizó, pero no se pudo abrir de nuevo.");
#if SETUP_QA
                if(!launched.WaitForExit(7000) || launched.ExitCode!=0)
                    throw new IOException("La copia actualizada no superó el autodiagnóstico de QA.");
                File.WriteAllText(Path.Combine(stage,"qa-result.txt"),"verified "+expected.ToString(3));
#endif
            }
            return 0;
        }catch(Exception e){
            var io=e as IOException;
            Report(io==null?"No se pudo completar la actualización de Malva. Abre Malva de nuevo desde Inicio.":io.Message);
            return 1;
        }finally{
            RemoveCandidate(stage);
            MarkFinished(stage);
        }
    }

    static bool ManagedTarget()
    {
        return IsMsiLocation(Target) && Plain(Path.Combine(Local,"Programs"),true)
          && Plain(Path.GetDirectoryName(Target),true) && Plain(Target,false) && RelatedProduct()!=null;
    }

    static bool SamePath(string actual,string expected)
    {
        if(String.IsNullOrEmpty(actual) || !Path.IsPathRooted(actual))return false;
        try{return string.Equals(Path.GetFullPath(actual).TrimEnd('\\'),Path.GetFullPath(expected).TrimEnd('\\'),
                                 StringComparison.OrdinalIgnoreCase);}
        catch(ArgumentException){return false;}catch(NotSupportedException){return false;}
    }

    static bool Plain(string path,bool directory)
    {
        if(directory?!Directory.Exists(path):!File.Exists(path))return false;
        var a=File.GetAttributes(path);
        return (a&FileAttributes.ReparsePoint)==0 && ((a&FileAttributes.Directory)!=0)==directory;
    }

    static void RemoveCandidate(string stage)
    {
        try{
            if(!Plain(stage,true))return;
            string file=Path.Combine(stage,InstallerFile);
            if(Plain(file,false))File.Delete(file);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static void Cleanup(string stage)
    {
        RemoveCandidate(stage);
        try{
            if(!Plain(stage,true))return;
            string helper=Path.Combine(stage,"msi-apply.exe");
            if(Plain(helper,false))File.Delete(helper);
            Directory.Delete(stage,false);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }

    static void MarkFinished(string stage)
    {
        try{
            if(!Plain(stage,true) || File.Exists(Path.Combine(stage,InstallerFile)))return;
            using(var status=new FileStream(Path.Combine(stage,"finished"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                status.WriteByte(1);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }

    internal static void PruneFinished()
    {
        try{
            if(!Plain(Path.GetDirectoryName(Updates),true) || !Plain(Updates,true))return;
            int inspected=0;
            foreach(string stage in Directory.EnumerateDirectories(Updates,"malva-msi-*",SearchOption.TopDirectoryOnly)){
                if(++inspected>32)return;
                string marker=Path.Combine(stage,"finished");
                if(!StageName.IsMatch(Path.GetFileName(stage)) || !Plain(stage,true) || !Plain(marker,false) ||
                   new FileInfo(marker).Length!=1 || File.Exists(Path.Combine(stage,InstallerFile)))continue;
                string helper=Path.Combine(stage,"msi-apply.exe");
                try{
                    if(Plain(helper,false))File.Delete(helper);
                    if(File.Exists(helper))continue;
                    File.Delete(marker);
                    Directory.Delete(stage,false);
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }

    static FileStream OpenAndVerify(string candidate,string hash)
    {
        if(!Plain(candidate,false) || !Digest.IsMatch(hash??""))throw new IOException("El paquete no es verificable.");
        var file=new FileStream(candidate,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            if(file.Length<1024 || file.Length>MaxDownload)throw new IOException("El tamaño del MSI no es válido.");
            using(var sha=SHA256.Create()){
                var actual=BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant();
                if(actual!=hash)throw new IOException("La huella SHA-256 del MSI ha cambiado.");
            }
            return file;
        }catch{file.Dispose();throw;}
    }

    static bool AwaitParent(int pid,long started)
    {
        Process parent;
        try{parent=Process.GetProcessById(pid);}catch(ArgumentException){return true;}
        using(parent){
            if(parent.HasExited)return true;
            if(parent.StartTime.ToUniversalTime().Ticks!=started || !SamePath(parent.MainModule.FileName,Target))return false;
            return parent.WaitForExit(15000);
        }
    }

    static Version FileVersion(string path)
    {
        if(!Plain(path,false))return null;
        var info=FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart);
    }

    static bool CompleteInstall(Version expected)
    {
        string bin=Path.GetDirectoryName(Target),voice=Path.Combine(bin,"Voice");
        return FileVersion(Target)==expected && Plain(voice,true) &&
            Plain(Path.Combine(voice,"device_voice.py"),false) && Plain(Path.Combine(voice,"device_piper.py"),false) &&
            Plain(Path.Combine(voice,"xtts_runner.py"),false) &&
            Plain(Path.Combine(voice,"device_whisper.py"),false) && Plain(Path.Combine(voice,"dictation_calls.py"),false) && Plain(Path.Combine(bin,"MalvaStartup.exe"),false) &&
            Plain(Path.Combine(bin,"Microsoft-WebView2-LICENSE.txt"),false) && Plain(Path.Combine(bin,"Microsoft-WebView2-NOTICE.txt"),false);
    }

    internal static bool MsiVersion(Version v)
    {return v!=null && v.Revision==-1 && v.Major<=255 && v.Minor<=255 && v.Build>=0 && v.Build<=65535;}

    static int Install(string candidate,bool repair)
    {
        var native=Path.Combine(Environment.SystemDirectory,"msiexec.exe");
        var args="/i \""+candidate+"\" /qn /norestart REBOOT=ReallySuppress ALLUSERS=\"\""+
            (repair?" REINSTALL=Client REINSTALLMODE=vomus":"");
        using(var process=Process.Start(new ProcessStartInfo(native,args){UseShellExecute=false,CreateNoWindow=true})){
            if(process==null)throw new IOException("No se inició Windows Installer.");
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    static void Report(string text)
    {
#if !SETUP_QA
        MessageBox.Show(text,"Actualizar Malva",MessageBoxButtons.OK,MessageBoxIcon.Warning);
#endif
    }

    static string ConfirmPackage(string file,Version expected)
    {
        uint db;
        if(MsiOpenDatabase(file,IntPtr.Zero,out db)!=0)throw new IOException("Windows no pudo leer el MSI descargado.");
        try{
            string code=Property(db,"ProductCode"),upgrade=Property(db,"UpgradeCode");
            string raw=Property(db,"ProductVersion"),scope=Property(db,"ALLUSERS");
            Guid id;Version version;
            if(!Guid.TryParseExact(code,"B",out id) || !string.Equals(upgrade,UpgradeCode,StringComparison.OrdinalIgnoreCase) ||
               !Version.TryParse(raw,out version) || !MsiVersion(version) || version!=expected || !String.IsNullOrEmpty(scope))
                throw new IOException("El MSI no corresponde a esta edición, cuenta y versión de Malva.");
            return id.ToString("B").ToUpperInvariant();
        }finally{MsiCloseHandle(db);}
    }

    static string Property(uint db,string name)
    {
        uint view,record;
        // Names only come from the constants above.
        string sql=String.Format("SELECT {0}Value{0} FROM {0}Property{0} WHERE {0}Property{0}='{1}'",(char)96,name);
        if(MsiDatabaseOpenView(db,sql,out view)!=0)throw new IOException("El MSI no tiene propiedades válidas.");
        try{
            if(MsiViewExecute(view,0)!=0)throw new IOException("El MSI no se pudo inspeccionar.");
            uint status=MsiViewFetch(view,out record);
            if(status==259)return null;
            if(status!=0)throw new IOException("No se pudo comprobar la identidad del MSI.");
            try{
                var text=new StringBuilder(128);
                uint length=(uint)text.Capacity;
                if(MsiRecordGetString(record,1,text,ref length)!=0)throw new IOException("Metadatos del MSI inválidos.");
                return text.ToString();
            }finally{MsiCloseHandle(record);}
        }finally{MsiCloseHandle(view);}
    }

    static Version RelatedProduct()
    {
        Version newest=null;
        for(uint i=0;i<32;i++){
            var code=new StringBuilder(39);
            if(MsiEnumRelatedProducts(UpgradeCode,0,i,code)!=0)break;
            Version version;
            if(Version.TryParse(InstalledPerUser(code.ToString(),"VersionString"),out version) &&
               MsiVersion(version) && (newest==null || version>newest))newest=version;
        }
        return newest;
    }

    static string InstalledPerUser(string code,string field)
    {
        const uint currentUserUnmanaged=2;
        var text=new StringBuilder(512);
        uint count=(uint)text.Capacity;
        return MsiGetProductInfoEx(code,null,currentUserUnmanaged,field,text,ref count)==0?text.ToString():null;
    }

    [DllImport("msi.dll",EntryPoint="MsiOpenDatabaseW",CharSet=CharSet.Unicode)]
    static extern uint MsiOpenDatabase(string name,IntPtr persistence,out uint handle);
    [DllImport("msi.dll",EntryPoint="MsiDatabaseOpenViewW",CharSet=CharSet.Unicode)]
    static extern uint MsiDatabaseOpenView(uint db,string query,out uint view);
    [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view,uint record);
    [DllImport("msi.dll")] static extern uint MsiViewFetch(uint view,out uint record);
    [DllImport("msi.dll",EntryPoint="MsiRecordGetStringW",CharSet=CharSet.Unicode)]
    static extern uint MsiRecordGetString(uint record,uint field,StringBuilder value,ref uint length);
    [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint handle);
    [DllImport("msi.dll",EntryPoint="MsiEnumRelatedProductsW",CharSet=CharSet.Unicode)]
    static extern uint MsiEnumRelatedProducts(string upgradeCode,uint reserved,uint index,StringBuilder product);
    [DllImport("msi.dll",EntryPoint="MsiGetProductInfoExW",CharSet=CharSet.Unicode)]
    static extern uint MsiGetProductInfoEx(string product,string sid,uint context,string property,StringBuilder value,ref uint length);
}
