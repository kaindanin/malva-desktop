using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ManagedVoiceBridge
{
    internal const string Origin = "https://servidor.taild9ba7a.ts.net:8444";
    internal const int Port = 18747;
    const string RuntimeHash = "DCE409744B088F94C6E37BA41F8100C384C27E029E843237364C602D30D475E5";
    const string RuntimeSource = "https://api.nuget.org/v3-flatcontainer/python/3.13.17/python.3.13.17.nupkg";
    static readonly SemaphoreSlim Gate = new SemaphoreSlim(1,1);
    static Process worker;

    internal static bool Supports(Uri page)
    { return page!=null && page.IsAbsoluteUri && page.GetLeftPart(UriPartial.Authority)==Origin; }

    internal static Task<string> Start()
    { return Task.Run(async delegate {
        await Gate.WaitAsync();
        try {
            var exe=typeof(ManagedVoiceBridge).Assembly.Location;
            var program=Path.GetDirectoryName(exe);
            var product=Path.GetFileName(program);
            // Build-only directories are not an installation and cannot provision the live profile.
            if(product!="Malva" && product!="Malva-Setup-QA") return null;
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(!String.Equals(program,Path.Combine(local,"Programs",product),StringComparison.OrdinalIgnoreCase))return null;
            var bundle=Path.Combine(program,"Voice");
            var script=Path.Combine(bundle,"device_voice.py");
            var archive=Path.Combine(bundle,"python-runtime.zip");
            if(!File.Exists(script))return null;
            var root=ManagedVoiceStore.Create(local,product);
            var python=PrepareRuntime(archive,root);
            var token=GetToken(root);
            if(worker==null || worker.HasExited){
                if(worker!=null) worker.Dispose();
                var args="-I -B \""+script+"\" --root \""+root+"\" --port "+Port+" --serve --parent "+Process.GetCurrentProcess().Id;
                var scratch=Directory.CreateDirectory(Path.Combine(root,"tmp")).FullName;
                var start=new ProcessStartInfo(python,args){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=bundle,WindowStyle=ProcessWindowStyle.Hidden};
                start.EnvironmentVariables["TEMP"]=scratch;
                start.EnvironmentVariables["TMP"]=scratch;
                start.EnvironmentVariables["PIP_NO_CACHE_DIR"]="1";
                worker=Process.Start(start);
            }
            if(worker==null)return null;
            for(int i=0;i<35;i++){
                if(worker.HasExited)return null;
                if(CheckStatus(token))return token;
                await Task.Delay(150);
            }
            return null;
        } finally { Gate.Release(); }
    }); }

    static string PrepareRuntime(string archive,string store)
    {
        var runtime=Path.Combine(store,"runtime-3.13.17");
        var python=Path.Combine(runtime,"tools","python.exe");
        if(File.Exists(python) && File.Exists(Path.Combine(runtime,".complete")))return python;
        if(!File.Exists(archive)){
            archive=Path.Combine(store,"private-python-3.13.17.zip");
            if(!File.Exists(archive))DownloadRuntime(archive);
        }
        VerifyRuntime(archive);
        var stage=Path.Combine(store,"runtime-stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        ZipFile.ExtractToDirectory(archive,stage);
        if(!File.Exists(Path.Combine(stage,"tools","python.exe")))throw new IOException("Incomplete packaged Python.");
        File.WriteAllText(Path.Combine(stage,".complete"),RuntimeHash);
        Directory.Move(stage,runtime);
        if(archive.StartsWith(store+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))File.Delete(archive);
        return python;
    }

    static void VerifyRuntime(string archive)
    {
        using(var file=File.OpenRead(archive))using(var sha=SHA256.Create()){
            if(BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=RuntimeHash)
                throw new IOException("Unexpected packaged Python.");
        }
    }

    static void DownloadRuntime(string target)
    {
        const int cap=24*1024*1024;
        var temporary=target+".pending";
        if(File.Exists(temporary))File.Delete(temporary);
        try {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var request=(HttpWebRequest)WebRequest.Create(RuntimeSource);
            request.AllowAutoRedirect=false;request.Timeout=15000;request.ReadWriteTimeout=15000;
            using(var response=(HttpWebResponse)request.GetResponse()){
                if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>cap)
                    throw new IOException("Private voice Python could not be downloaded.");
                using(var input=response.GetResponseStream()) using(var output=File.Open(temporary,FileMode.CreateNew)){
                    var buffer=new byte[65536];int read,total=0;
                    var start=Stopwatch.StartNew();
                    while((read=input.Read(buffer,0,buffer.Length))>0){
                        total+=read;
                        if(total>cap || start.Elapsed>TimeSpan.FromSeconds(60))throw new IOException("Python download exceeded its limit.");
                        output.Write(buffer,0,read);
                    }
                }
            }
            VerifyRuntime(temporary);
            File.Move(temporary,target);
        } finally { if(File.Exists(temporary))File.Delete(temporary); }
    }

    static string GetToken(string root)
    {
        var file=Path.Combine(root,"pairing.txt");
        if(!File.Exists(file)){
            var raw=new byte[32]; using(var rng=RandomNumberGenerator.Create())rng.GetBytes(raw);
            var token=Convert.ToBase64String(raw).TrimEnd('=').Replace('+','-').Replace('/','_');
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(output,Encoding.ASCII)) writer.Write(token);
        }
        var value=File.ReadAllText(file,Encoding.ASCII);
        if(!Regex.IsMatch(value,@"\A[A-Za-z0-9_-]{43}\z")) throw new IOException("Invalid managed voice token.");
        return value;
    }

    static bool CheckStatus(string token)
    {
        try {
            var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+Port+"/status");
            request.Proxy=null;request.Timeout=500;request.AllowAutoRedirect=false;
            request.Headers.Add("Origin",Origin);
            request.Headers[HttpRequestHeader.Authorization]="Bearer "+token;
            using(var response=(HttpWebResponse)request.GetResponse())return response.StatusCode==HttpStatusCode.OK;
        }catch(WebException){return false;}
    }
}
