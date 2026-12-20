using System;
using System.Collections.Generic;
using System.IO;

// This disposable directory is distinct from the server and the existing user profile.
internal static class ManagedVoiceStore
{
    const string Marker = ".malva-voice-store";
    const string StoreVersion = "malva-desktop-voice-v1";

    internal static string PathFor(string local, string product)
    { return Path.GetFullPath(Path.Combine(local, product, "VoicePackages")); }

    static void CheckOrdinary(string path)
    {
        for (var item=path; !String.IsNullOrEmpty(item); item=Path.GetDirectoryName(item))
            if ((File.Exists(item) || Directory.Exists(item)) &&
                (File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Voice package path must not use a junction or symlink.");
    }

    internal static string Create(string local, string product)
    {
        var root=PathFor(local,product);
        CheckOrdinary(root);
        var marker=Path.Combine(root,Marker);
        if(Directory.Exists(root)){CheckMarker(marker);return root;}
        Directory.CreateDirectory(root);
        CheckOrdinary(root);
        using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(file))writer.Write(StoreVersion);
        return root;
    }

    static void CheckMarker(string path)
    {
        CheckOrdinary(path);
        if (!File.Exists(path) || new FileInfo(path).Length!=StoreVersion.Length ||
            File.ReadAllText(path)!=StoreVersion) throw new IOException("Not a Malva-managed voice store.");
    }

    internal static bool Remove(string local, string product)
    {
        var root=PathFor(local,product);
        try {
            CheckOrdinary(root);
            if (!Directory.Exists(root)) return true;
            var marker=Path.Combine(root,Marker);
            CheckMarker(marker);
            var walk=new Stack<string>();
            var dirs=new List<string>();
            var files=new List<string>();
            walk.Push(root);
            while(walk.Count!=0){
                var dir=walk.Pop();
                CheckOrdinary(dir);
                dirs.Add(dir);
                foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                    if(!path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Invalid voice package path.");
                    var attrs=File.GetAttributes(path);
                    if((attrs&FileAttributes.ReparsePoint)!=0) throw new IOException("Unexpected voice link.");
                    if((attrs&FileAttributes.Directory)!=0) walk.Push(path);
                    else if(!path.Equals(marker,StringComparison.OrdinalIgnoreCase)) files.Add(path);
                }
            }
            foreach(var file in files){CheckOrdinary(file);File.Delete(file);}
            for(int i=dirs.Count-1;i>0;i--){CheckOrdinary(dirs[i]);Directory.Delete(dirs[i]);}
            CheckMarker(marker);
            File.Delete(marker);
            Directory.Delete(root);
            return true;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
}
