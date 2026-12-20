using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class WindowsBrandIcon
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern void SHChangeNotify(uint type,uint flags,string path,IntPtr other);

    internal static void Update(string profile,string target,Icon icon)
    {
        try {
            string folder=Path.Combine(profile,"WindowsIcon");
            if(icon!=null) Directory.CreateDirectory(folder);
            if(!Directory.Exists(folder) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
            string current=Path.Combine(folder,"current");
            if(File.Exists(current) && (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return;
            string previous=ReadName(current);
            string next=null;
            if(icon!=null){
                byte[] bytes;
                using(var stream=new MemoryStream()){icon.Save(stream);bytes=stream.ToArray();}
                using(var sha=SHA256.Create())next="portrait-"+BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()+".ico";
                string file=Path.Combine(folder,next);
                if(!File.Exists(file) || (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) {
                    if(File.Exists(file))return;
                    File.WriteAllBytes(file,bytes);
                }
                if(previous!=next) File.WriteAllText(current,next);
            }
            ApplyToStart(target,next==null ? null : Path.Combine(folder,next));
            if(next==null && File.Exists(current) && (File.GetAttributes(current)&FileAttributes.ReparsePoint)==0)File.Delete(current);
            if(previous!=null && previous!=next){
                string old=Path.Combine(folder,previous);
                if(File.Exists(old) && (File.GetAttributes(old)&FileAttributes.ReparsePoint)==0)File.Delete(old);
            }
        }catch(Exception e){System.Diagnostics.Trace.WriteLine(e.GetType().Name);}
    }

    static string ReadName(string marker)
    {
        if(!File.Exists(marker) || (File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0 ||
           new FileInfo(marker).Length!=77)return null;
        string name=File.ReadAllText(marker);
        return System.Text.RegularExpressions.Regex.IsMatch(name,@"\Aportrait-[a-f0-9]{64}\.ico\z")?name:null;
    }

    internal static void RefreshCached(string profile,string target)
    {
        try{
            string folder=Path.Combine(profile,"WindowsIcon");
            if(!Directory.Exists(folder) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return;
            string name=ReadName(Path.Combine(folder,"current"));
            if(name==null)return;
            string icon=Path.Combine(folder,name);
            if(File.Exists(icon) && (File.GetAttributes(icon)&FileAttributes.ReparsePoint)==0 &&
               new FileInfo(icon).Length<=131072)ApplyToStart(target,icon);
        }catch(Exception e){System.Diagnostics.Trace.WriteLine(e.GetType().Name);}
    }

    internal static Icon ReadCached(string profile)
    {
        try {
            string folder=Path.Combine(profile,"WindowsIcon");
            if(!Directory.Exists(folder) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)return null;
            string name=ReadName(Path.Combine(folder,"current"));
            if(name==null)return null;
            string path=Path.Combine(folder,name);
            if(!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 ||
               new FileInfo(path).Length>131072)return null;
            using(var file=File.OpenRead(path))using(var icon=new Icon(file))return (Icon)icon.Clone();
        }catch(Exception e){System.Diagnostics.Trace.WriteLine(e.GetType().Name);return null;}
    }

    static void ApplyToStart(string target,string icon)
    {
        var menu=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if(String.IsNullOrEmpty(menu))return;
        foreach(string shortcut in new[]{Path.Combine(menu,"Malva","Malva.lnk"),Path.Combine(menu,"Malva.lnk")}){
            if(File.Exists(shortcut) && (File.GetAttributes(shortcut)&FileAttributes.ReparsePoint)==0)
                ApplyShortcut(shortcut,target,icon);
        }
    }

    internal static bool ApplyShortcut(string path,string target,string icon)
    {
        object shell=null,link=null;
        try{
            var type=Type.GetTypeFromProgID("WScript.Shell");
            if(type==null)return false;
            shell=Activator.CreateInstance(type);
            link=type.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
            type=link.GetType();
            var existing=(string)type.InvokeMember("TargetPath",BindingFlags.GetProperty,null,link,null);
            if(!String.Equals(existing,target,StringComparison.OrdinalIgnoreCase))return false;
            var old=(string)type.InvokeMember("IconLocation",BindingFlags.GetProperty,null,link,null);
            string value=(icon??target)+",0";
            if(String.Equals(old==null?null:old.Replace(", ",","),value,StringComparison.OrdinalIgnoreCase))return true;
            type.InvokeMember("IconLocation",BindingFlags.SetProperty,null,link,new object[]{value});
            type.InvokeMember("Save",BindingFlags.InvokeMethod,null,link,null);
            SHChangeNotify(0x00002000,0x0005,path,IntPtr.Zero); // SHCNE_UPDATEITEM, SHCNF_PATHW
            return true;
        }finally{
            if(link!=null && Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);
            if(shell!=null && Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);
        }
    }
}
