using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Malva")]
[assembly: AssemblyProduct("Malva")]

internal static class LyraelUpdate
{
    internal const string Repo = "kaindanin/malva-desktop";
    internal const string Asset = "MalvaDesktop.exe";
    const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const int MaxDownload = 16 * 1024 * 1024;
    const int MaxMetadata = 128 * 1024;
    static readonly Version Installed = typeof(LyraelUpdate).Assembly.GetName().Version;
    static readonly Regex TagPattern = new Regex(@"^v(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z", RegexOptions.CultureInvariant);
    static readonly Regex HashPattern = new Regex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    static readonly Regex StagePattern = new Regex(@"^malva-update-[a-f0-9]{32}$", RegexOptions.CultureInvariant);

    sealed class Release {
        public Version Version;
        public string Hash;
        public Uri Download;
        public int Length;
    }
    sealed class Metadata {
        public string tag_name { get; set; }
        public bool? draft { get; set; }
        public bool? prerelease { get; set; }
        public AssetInfo[] assets { get; set; }
    }
    sealed class AssetInfo {
        public string name { get; set; }
        public string state { get; set; }
        public string digest { get; set; }
        public string browser_download_url { get; set; }
        public int size { get; set; }
    }

    static Release Decode(string json, Version installed)
    {
        if(json.Length>MaxMetadata) throw new InvalidDataException();
        var meta=new JavaScriptSerializer {MaxJsonLength=MaxMetadata,RecursionLimit=16}.Deserialize<Metadata>(json);
        if(meta==null || meta.draft!=false || meta.prerelease!=false || !TagPattern.IsMatch(meta.tag_name??""))
            throw new InvalidDataException("La versión no es estable o no es válida.");
        var version=Version.Parse(meta.tag_name.Substring(1));
        if(version <= new Version(installed.Major,installed.Minor,installed.Build)) return null;
        AssetInfo asset=null;
        foreach(var candidate in meta.assets??new AssetInfo[0]){
            if(candidate==null || candidate.name!=Asset)continue;
            if(asset!=null)throw new InvalidDataException("Hay más de un instalable.");
            asset=candidate;
        }
        var expected="https://github.com/" + Repo + "/releases/download/" + meta.tag_name + "/" + Asset;
        if(asset==null || asset.state!="uploaded" || asset.browser_download_url!=expected ||
           asset.size<1024 || asset.size>MaxDownload || asset.digest==null ||
           !asset.digest.StartsWith("sha256:",StringComparison.Ordinal) || !HashPattern.IsMatch(asset.digest.Substring(7)))
            throw new InvalidDataException("GitHub no ofrece un instalable verificable para esta versión.");
        return new Release {Version=version,Hash=asset.digest.Substring(7),Download=new Uri(expected),Length=asset.size};
    }

    static Release DecodeInstaller(string json,Version installed,bool missingVoice)
    {
        if(json.Length>MaxMetadata)throw new InvalidDataException();
        var meta=new JavaScriptSerializer {MaxJsonLength=MaxMetadata,RecursionLimit=16}.Deserialize<Metadata>(json);
        if(meta==null || meta.draft!=false || meta.prerelease!=false || !TagPattern.IsMatch(meta.tag_name??""))return null;
        var version=Version.Parse(meta.tag_name.Substring(1));
        var current=new Version(installed.Major,installed.Minor,installed.Build);
        if(version<current || (version==current && !missingVoice))return null;
        if(!MsiDesktopUpdate.MsiVersion(version))throw new InvalidDataException("La versión del MSI no es válida.");
        var name=MsiDesktopUpdate.AssetPrefix+version.ToString(3)+".msi";
        AssetInfo asset=null;
        foreach(var candidate in meta.assets??new AssetInfo[0]){
            if(candidate==null || candidate.name!=name)continue;
            if(asset!=null)throw new InvalidDataException("Hay más de un MSI.");
            asset=candidate;
        }
        if(asset==null)return null;
        var link="https://github.com/"+Repo+"/releases/download/"+meta.tag_name+"/"+name;
        if(asset.state!="uploaded" || asset.browser_download_url!=link || asset.size<1024 ||
           asset.size>MsiDesktopUpdate.MaxDownload || asset.digest==null || !asset.digest.StartsWith("sha256:",StringComparison.Ordinal) ||
           !HashPattern.IsMatch(asset.digest.Substring(7)))throw new InvalidDataException("El MSI publicado no es verificable.");
        return new Release{Version=version,Hash=asset.digest.Substring(7),Download=new Uri(link),Length=asset.size};
    }

    static bool IsAssetCdn(Uri uri)
    {
        return uri!=null && uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" &&
            (uri.Host=="release-assets.githubusercontent.com" || uri.Host=="objects.githubusercontent.com");
    }

    static HttpClient NewClient()
    {
        // The standalone Framework compiler can otherwise default to SSL 3.0 and TLS 1.0.
        // Require TLS 1.2 for GitHub and keep normal Windows certificate validation.
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}) {Timeout=TimeSpan.FromSeconds(25)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MalvaDesktop/"+Installed.ToString(3));
        return client;
    }

    static async Task<HttpResponseMessage> Fetch(HttpClient client,Uri initial,bool asset)
    {
        Uri current=initial;
        for(int i=0;i<3;i++){
            var response=await client.GetAsync(current);
            int status=(int)response.StatusCode;
            if(status>=300 && status<400 && asset && IsAssetCdn(response.Headers.Location)){
                current=response.Headers.Location;
                response.Dispose();
                continue;
            }
            if(response.IsSuccessStatusCode || (!asset && response.StatusCode==HttpStatusCode.NotFound))return response;
            response.Dispose();
            throw new IOException("GitHub devolvió HTTP "+status+".");
        }
        throw new IOException("GitHub devolvió una redirección no prevista.");
    }

    static string Hash(string path)
    {
        using(var file=File.OpenRead(path))
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant();
    }

    static Process Run(string path,string flags)
    { return Process.Start(new ProcessStartInfo(path,flags){UseShellExecute=false,CreateNoWindow=true}); }

    const string ClickKind="malva-msi-update-click";
    internal const string LocalUpdateOrigin="http://127.0.0.1:8001";
    internal static bool SupportsOrigin(Uri source)
    {
        if(source==null || !source.IsAbsoluteUri || source.UserInfo!="")return false;
        string origin=source.GetLeftPart(UriPartial.Authority);
        return origin==LocalUpdateOrigin || origin==ManagedVoiceBridge.Origin;
    }

    internal static string ClickScript(string token,string origin)
    {
        var encode=new JavaScriptSerializer();
        return @"(() => {
  if(window!==window.top||location.origin!=="+encode.Serialize(origin)+@"||typeof chrome?.webview?.postMessage!=='function')return;
  const post=chrome.webview.postMessage.bind(chrome.webview);
  const known=v=>typeof v==='string'&&/^\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(v);
  const deliver=version=>post({kind:'"+ClickKind+@"',token:"+encode.Serialize(token)+@",version});
  const local=location.origin==="+encode.Serialize(LocalUpdateOrigin)+@";
  let resolving=false;
  window.addEventListener('click',ev=>{
    if(!ev.isTrusted||ev.defaultPrevented||ev.button!==0||ev.ctrlKey||ev.metaKey||ev.shiftKey||ev.altKey||
       !/^\/gui(?:\/|$)/.test(location.pathname)||!(ev.target instanceof Element))return;
    const marked=ev.target.closest('button[data-malva-update-version]');
    const version=marked?.getAttribute('data-malva-update-version');
    if(marked&&!marked.disabled&&known(version)){
      ev.preventDefault();ev.stopImmediatePropagation();deliver(version);return;
    }
    // Older versions of the same web UI omit the version marker on localhost.
    // Use this one sidebar control only. Native code still independently verifies
    // the exact selected version, its official GitHub asset, checksum and MSI.
    const button=local&&ev.target.closest('button.malva-nav-button');
    const label=button&&button.getAttribute('aria-label');
    if(!button||button.disabled||marked||
       (label!=='Hay una actualización disponible'&&label!=='Update available'))return;
    ev.preventDefault();ev.stopImmediatePropagation();
    if(resolving)return;
    const source=location.href;
    resolving=true;button.disabled=true;
    fetch('/v1/lyrael/desktop-release',{credentials:'same-origin',cache:'no-store',redirect:'error',signal:AbortSignal.timeout(6000)})
      .then(async response=>{
        const body=response.ok&&await response.json();
        if(!known(body?.version)||location.href!==source||!button.isConnected)throw Error();
        deliver(body.version);
      }).catch(()=>{button.title='No se pudo comprobar la actualización. Vuelve a pulsar para reintentar.';})
      .finally(()=>{resolving=false;button.disabled=false;});
  },true);
})();";
    }

    internal static string ReadClick(string json,string token)
    {
        if(String.IsNullOrEmpty(json)||json.Length>256||String.IsNullOrEmpty(token)||json.IndexOf(token,StringComparison.Ordinal)<0)return null;
        try{
            var fields=new JavaScriptSerializer{MaxJsonLength=256,RecursionLimit=3}.DeserializeObject(json)
                as System.Collections.Generic.Dictionary<string,object>;
            object kind,key,version;
            if(fields!=null && fields.Count==3 && fields.TryGetValue("kind",out kind) && (kind as string)==ClickKind &&
               fields.TryGetValue("token",out key) && (key as string)==token && fields.TryGetValue("version",out version) &&
               TagPattern.IsMatch("v"+(version as string)))return version as string;
        }catch(ArgumentException){}catch(InvalidOperationException){}
        return null;
    }

    static async Task<bool> OfferInstaller(IWin32Window owner,Release installer,Func<bool> startHidden,bool confirmedClick=false)
    {
        string version=installer.Version.ToString(3);
        if(!confirmedClick && MessageBox.Show(owner,"¿Instalar Malva "+version+"? Se descargarán todos los componentes de la aplicación de Windows, incluidos los archivos de voz que instala Malva. Se cerrará y volverá a abrir solo esta aplicación. Tus sesiones, ajustes y paquetes de voz se conservan.",
            "Actualizar Malva",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
        string stage=MsiDesktopUpdate.CreateStage();
        try {
            string candidate=Path.Combine(stage,MsiDesktopUpdate.InstallerFile);
            using(var loader=NewClient()){
                loader.MaxResponseContentBufferSize=MsiDesktopUpdate.MaxDownload;
                loader.Timeout=TimeSpan.FromMinutes(3);
                using(var file=await Fetch(loader,installer.Download,true)){
                    byte[] bytes=await file.Content.ReadAsByteArrayAsync();
                    if(bytes.Length!=installer.Length)throw new InvalidDataException("El tamaño del MSI no coincide con GitHub.");
                    using(var output=new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        await output.WriteAsync(bytes,0,bytes.Length);
                }
            }
            MsiDesktopUpdate.Prepare(candidate,installer.Version,installer.Hash);
            return MsiDesktopUpdate.HandOff(stage,installer.Version,installer.Hash,startHidden!=null && startHidden());
        }catch{
            MsiDesktopUpdate.Cleanup(stage);
            throw;
        }
    }

    internal static async Task<bool> OfferAsync(IWin32Window owner=null,Func<bool> startHidden=null,string clickedVersion=null)
    {
        using(var client=NewClient()){
            client.MaxResponseContentBufferSize=MaxMetadata;
            Release update;
            Release installer;
            var current=new Version(Installed.Major,Installed.Minor,Installed.Build);
            bool msiManaged=MsiDesktopUpdate.IsMsiChannel(Application.ExecutablePath);
            if(clickedVersion!=null && !msiManaged)
                throw new InvalidDataException("La actualizacion directa requiere la instalacion MSI de Malva.");
            using(var meta=await Fetch(client,new Uri(Api),false)){
                if(meta.StatusCode==HttpStatusCode.NotFound) {
                    if(clickedVersion!=null)throw new InvalidDataException("Ya no hay una actualizacion disponible.");
                    MessageBox.Show(owner,"No hay una versión estable publicada en GitHub.","Malva");
                    return false;
                }
                var json=await meta.Content.ReadAsStringAsync();
                bool needsRepair=msiManaged && MsiDesktopUpdate.NeedsRepair(current);
                installer=msiManaged?DecodeInstaller(json,Installed,needsRepair):null;
                // Never update just the old executable of a registered MSI.
                // Distinguish a missing repair/upgrade from "up to date".
                if(msiManaged && installer==null){
                    var manifest=new JavaScriptSerializer {MaxJsonLength=MaxMetadata,RecursionLimit=16}.Deserialize<Metadata>(json);
                    Version newest;
                    if(manifest==null || manifest.draft!=false || manifest.prerelease!=false ||
                       !TagPattern.IsMatch(manifest.tag_name??"") || !Version.TryParse(manifest.tag_name.Substring(1),out newest))
                        throw new InvalidDataException("La versión publicada no es válida.");
                    if(newest>current || (newest==current && needsRepair))
                        throw new InvalidDataException("No hay un MSI verificable para esta versión de Malva.");
                }
                update=msiManaged?null:Decode(json,Installed);
            }
            if(clickedVersion!=null && (installer==null || installer.Version.ToString(3)!=clickedVersion || installer.Version<=current))
                throw new InvalidDataException("Ha cambiado la version publicada. Vuelve a pulsar la flecha cuando aparezca.");
            if(installer!=null)return await OfferInstaller(owner,installer,startHidden,clickedVersion!=null);
            if(update==null){MessageBox.Show(owner,"Ya tienes la última versión estable ("+Installed.ToString(3)+").","Malva");return false;}
            if(MessageBox.Show(owner,"Está disponible Malva "+update.Version+".\n\n"+
                "Se descargará desde GitHub y se reiniciará solo esta aplicación. ¿Instalar ahora?",
                "Actualizar Malva",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
            var target=Application.ExecutablePath;
            if(!String.Equals(Path.GetFileName(target),Asset,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Para actualizar, el ejecutable debe llamarse "+Asset+".");
            string stage=Path.Combine(Path.GetDirectoryName(target),"malva-update-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            string candidate=Path.Combine(stage,"candidate.exe");
            try {
                using(var loader=NewClient()){
                    loader.MaxResponseContentBufferSize=MaxDownload;
                    using(var file=await Fetch(loader,update.Download,true)){
                        byte[] bytes=await file.Content.ReadAsByteArrayAsync();
                        if(bytes.Length!=update.Length)throw new InvalidDataException("El tamaño no coincide con GitHub.");
                        File.WriteAllBytes(candidate,bytes);
                    }
                }
                if(Hash(candidate)!=update.Hash)throw new InvalidDataException("La huella SHA-256 no coincide con GitHub.");
                var version=FileVersionInfo.GetVersionInfo(candidate);
                if(version.FileMajorPart!=update.Version.Major || version.FileMinorPart!=update.Version.Minor ||
                   version.FileBuildPart!=update.Version.Build)throw new InvalidDataException("La versión del ejecutable no coincide.");
                using(var smoke=Run(candidate,"--self-test")){
                    if(!await Task.Run(()=>smoke.WaitForExit(7000)) || smoke.ExitCode!=0)
                        throw new InvalidDataException("El ejecutable descargado no pasó la comprobación de inicio.");
                }
                string helper=Path.Combine(stage,"apply.exe");
                File.Copy(target,helper);
                File.WriteAllText(Path.Combine(stage,"verified.sha256"),update.Hash,Encoding.ASCII);
                bool resumeInTray=startHidden!=null && startHidden();
                string helperArguments="--apply-update "+Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)+
                    (resumeInTray?" --tray":"");
                using(var child=Run(helper,helperArguments)) {
                    if(child==null)throw new IOException("No se pudo iniciar el actualizador local.");
                }
                return true;
            } catch {
                foreach(string file in new[]{candidate,Path.Combine(stage,"apply.exe"),Path.Combine(stage,"verified.sha256")}){
                    try{File.Delete(file);}catch{}
                }
                try{Directory.Delete(stage);}catch{}
                throw;
            }
        }
    }

    internal static int Apply(string pid,bool startHidden=false)
    {
        string helper=Application.ExecutablePath;
        string stage=Path.GetDirectoryName(helper);
        if(Path.GetFileName(helper)!="apply.exe" || !StagePattern.IsMatch(Path.GetFileName(stage)) ||
            (File.GetAttributes(stage)&FileAttributes.ReparsePoint)!=0)return 2;
        string target=Path.Combine(Path.GetDirectoryName(stage),Asset);
        string previous=Path.Combine(stage,"previous.exe");
        string candidate=Path.Combine(stage,"candidate.exe");
        string hashFile=Path.Combine(stage,"verified.sha256");
        bool swapped=false;
        try{
            int parentId;
            if(!Int32.TryParse(pid,NumberStyles.None,CultureInfo.InvariantCulture,out parentId) || parentId<=0 ||
               !File.Exists(target) || !File.Exists(candidate))return 2;
            if((File.GetAttributes(candidate)&FileAttributes.ReparsePoint)!=0 ||
               (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)return 2;
            string expected=File.ReadAllText(hashFile);
            if(!HashPattern.IsMatch(expected) || Hash(candidate)!=expected)return 2;
            Process parent=null;
            try{parent=Process.GetProcessById(parentId);}catch(ArgumentException){}
            if(parent!=null){
                using(parent){
                    if(!parent.HasExited && !String.Equals(parent.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))return 2;
                    if(!parent.WaitForExit(15000))return 2;
                }
            }
            File.Replace(candidate,target,previous);
            swapped=true;
            // The updater never clears the WebView2 profile. The new executable
            // loads the current web interface on its first GUI navigation.
            using(var launched=Run(target,startHidden?"--tray":"")){
                if(launched==null || launched.WaitForExit(700))throw new IOException();
            }
            try { File.Delete(hashFile); } catch (IOException) {} catch (UnauthorizedAccessException) {}
            // Keep the previous executable in this update directory for manual recovery.
            return 0;
        }catch(Exception){
            if(swapped){
                try{File.Replace(previous,target,null);using(var restored=Run(target,startHidden?"--tray":"")){}}
                catch(Exception){}
            } else {
                try{using(var restarted=Run(target,startHidden?"--tray":"")){}}catch(Exception){}
            }
            MessageBox.Show("No se pudo completar la actualización. Si Malva no vuelve a abrirse, vuelve a iniciarla desde el acceso habitual.","Malva");
            return 1;
        }
    }

    internal static bool SelfTest()
    {
        const string digest="sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v1.2.3\",\"assets\":[{"+
             "\"name\":\""+Asset+"\",\"state\":\"uploaded\",\"size\":4096,\"digest\":\""+digest+"\",\"browser_download_url\":\"https://github.com/"+Repo+
             "/releases/download/v1.2.3/"+Asset+"\"}]}";
        if(Decode(json,new Version(1,2,2))==null || Decode(json,new Version(1,2,3,7))!=null ||
           !IsAssetCdn(new Uri("https://release-assets.githubusercontent.com/a")) ||
           IsAssetCdn(new Uri("https://release-assets.githubusercontent.com.example.org/a")))return false;
        foreach(string bad in new[]{json.Replace("v1.2.3","v1.2.3-beta"),json.Replace(digest,""),json.Replace(Repo,"other/app"),
                                   json.Replace("\"draft\":false","\"draft\":true"),json.Replace("\"prerelease\":false","\"prerelease\":true")}) {
            try{Decode(bad,new Version(1,2,2));return false;}catch(InvalidDataException){}
        }
        var msi=json.Replace(Asset,MsiDesktopUpdate.AssetPrefix+"1.2.3.msi");
        if(DecodeInstaller(msi,new Version(1,2,2),false)==null ||
           DecodeInstaller(msi,new Version(1,2,3),true)==null ||
           DecodeInstaller(msi,new Version(1,2,3),false)!=null ||
           DecodeInstaller(msi,new Version(1,2,4),true)!=null ||
           DecodeInstaller(msi.Replace("\"draft\":false","\"draft\":true"),new Version(1,2,2),false)!=null)return false;
        try{DecodeInstaller(msi.Replace(Repo,"other/app"),new Version(1,2,2),false);return false;}catch(InvalidDataException){}
        return true;
    }
}

