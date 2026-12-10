using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class EmbeddedBrowser
{
    const string CoreName="Microsoft.Web.WebView2.Core";
    const string WinFormsName="Microsoft.Web.WebView2.WinForms";
    static readonly Assembly Current=typeof(EmbeddedBrowser).Assembly;

    internal static void Register()
    {
        AppDomain.CurrentDomain.AssemblyResolve+=delegate(object sender,ResolveEventArgs e) {
            var name=new AssemblyName(e.Name).Name;
            if(name!=CoreName && name!=WinFormsName)return null;
            foreach(var loaded in AppDomain.CurrentDomain.GetAssemblies())
                if(String.Equals(loaded.FullName,e.Name,StringComparison.Ordinal))return loaded;
            return Assembly.Load(Resource(name+".dll"));
        };
    }

    internal static string LoaderPath(string appDirectory)
    {
        // The Windows process architecture, not the architecture of the OS under emulation.
        string architecture=IntPtr.Size==4?"x86":"x64";
        SystemInfo info;
        GetSystemInfo(out info);
        if(info.Architecture==12 && IntPtr.Size==8)architecture="arm64";
        byte[] loader=Resource(architecture+".WebView2Loader.dll");
        string folder=Path.Combine(appDirectory,"webview2-"+Digest(loader).Substring(0,20));
        Directory.CreateDirectory(folder);
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ruta de WebView2 no válida.");
        string file=Path.Combine(folder,"WebView2Loader.dll");
        if(File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Biblioteca no válida.");
        if(!File.Exists(file) || Digest(File.ReadAllBytes(file))!=Digest(loader)){
            string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try {
                File.WriteAllBytes(temp,loader);
                if(File.Exists(file))File.Replace(temp,file,null);
                else File.Move(temp,file);
            } finally { if(File.Exists(temp))File.Delete(temp); }
        }
        if(Digest(File.ReadAllBytes(file))!=Digest(loader))throw new IOException("No se pudo comprobar la biblioteca WebView2.");
        return folder;
    }

    static string Digest(byte[] bytes)
    {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }

    internal static byte[] Resource(string name)
    {
        using(var src=Current.GetManifestResourceStream("Lyrael."+name)){
            if(src==null)throw new InvalidOperationException("Recurso de Microsoft WebView2 ausente.");
            using(var data=new MemoryStream()){src.CopyTo(data);return data.ToArray();}
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct SystemInfo {
        public ushort Architecture,Reserved;
        public uint PageSize;
        public IntPtr MinAddress,MaxAddress;
        public UIntPtr ActiveProcessorMask;
        public uint NumberOfProcessors,ProcessorType,AllocationGranularity;
        public ushort ProcessorLevel,ProcessorRevision;
    }
    [DllImport("kernel32.dll")] static extern void GetSystemInfo(out SystemInfo info);
}
