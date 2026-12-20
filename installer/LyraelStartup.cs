using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class LyraelStartupRegistration
{
#if SETUP_QA
    const string ProgramFolder = "Malva-Setup-QA";
    const string LegacyProgramFolder = "Lyrael-Setup-QA";
    const string ValueName = "LyraelDesktopSetupQA";
#else
    const string ProgramFolder = "Malva";
    const string LegacyProgramFolder = "Lyrael";
    const string ValueName = "LyraelDesktop";
#endif
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static int Main(string[] args)
    {
        if(args.Length != 1 || (args[0] != "--enable" && args[0] != "--remove" && args[0] != "--migrate" && args[0] != "--refresh-icon")) return 2;
        try {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var expected = Path.GetFullPath(Path.Combine(local, "Programs", ProgramFolder));
            var running = Path.GetDirectoryName(typeof(LyraelStartupRegistration).Assembly.Location);
            if(!String.Equals(running, expected, StringComparison.OrdinalIgnoreCase) ||
               (File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0) return 3;
            var target = Path.Combine(expected, "MalvaDesktop.exe");
            var legacyValue = "\"" + Path.Combine(local, "Programs", LegacyProgramFolder, "LyraelDesktop.exe") + "\" --tray";
            var value = "\"" + target + "\" --tray";
            if(args[0] == "--refresh-icon"){
#if !SETUP_QA
                WindowsBrandIcon.RefreshCached(Path.Combine(local,"LyraelDesktop"),target);
#endif
                return 0;
            }
            if(args[0] == "--enable" || args[0] == "--migrate"){
                if(!File.Exists(target) || (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0) return 4;
                using(var run=Registry.CurrentUser.CreateSubKey(RunKey)){
                    if(run==null) return 5;
                    if(args[0] == "--refresh-icon"){
                WindowsBrandIcon.RefreshCached(Path.Combine(local,"LyraelDesktop"),target);
                return 0;
            }
            if(args[0] == "--enable" || String.Equals(run.GetValue(ValueName) as string,legacyValue,StringComparison.OrdinalIgnoreCase))
                        run.SetValue(ValueName,value,RegistryValueKind.String);
                }
            } else {
                using(var run=Registry.CurrentUser.OpenSubKey(RunKey,true)){
                    if(run!=null && String.Equals(run.GetValue(ValueName) as string,value,StringComparison.OrdinalIgnoreCase))
                        run.DeleteValue(ValueName,false);
                }
            }
            if(args[0]=="--remove"){
                RemoveOwnUpdateFiles(expected);
                if(!ManagedVoiceStore.Remove(local,ProgramFolder))return 8;
            }
            return 0;
        }catch(IOException){return 6;}catch(UnauthorizedAccessException){return 7;}
    }

    static void RemoveOwnUpdateFiles(string folder)
    {
        foreach(string stage in Directory.EnumerateDirectories(folder,"malva-update-*",SearchOption.TopDirectoryOnly)){
            if(!Regex.IsMatch(Path.GetFileName(stage),@"^malva-update-[a-f0-9]{32}$") ||
               (File.GetAttributes(stage)&FileAttributes.ReparsePoint)!=0) continue;
            foreach(string file in new[]{"previous.exe","candidate.exe","apply.exe","verified.sha256"}){
                string path=Path.Combine(stage,file);
                try {
                    if(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0) File.Delete(path);
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            // Only empty update directories may be removed; unknown files are never deleted.
            try {Directory.Delete(stage,false);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
