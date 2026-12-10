using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class DesktopRequest
{
    internal string Id, Action;
    internal bool Value;
    internal TrayPalette Palette;

    internal static DesktopRequest Read(string json)
    {
        if(String.IsNullOrEmpty(json) || json.Length>1024)return null;
        try{
            var fields=new JavaScriptSerializer{MaxJsonLength=1024,RecursionLimit=5}.DeserializeObject(json)
                as Dictionary<string,object>;
            if(fields==null || !Equal(fields,"kind","malva-desktop"))return null;
            object id,action;
            if(!fields.TryGetValue("id",out id) || !(id is string) ||
               !Regex.IsMatch((string)id,@"\A[A-Za-z0-9_-]{1,64}\z",RegexOptions.CultureInvariant) ||
               !fields.TryGetValue("action",out action) || !(action is string))return null;
            var result=new DesktopRequest{Id=(string)id,Action=(string)action};
            if(result.Action=="get" || result.Action=="configure" || result.Action=="checkUpdate")
                return fields.Count==3?result:null;
            if(fields.Count!=4)return null;
            object payload;
            if(result.Action=="setStartup" || result.Action=="setLocalActions"){
                if(!fields.TryGetValue("value",out payload) || !(payload is bool))return null;
                result.Value=(bool)payload;
            }else if(result.Action=="theme"){
                if(!fields.TryGetValue("theme",out payload))return null;
                var palette=payload as Dictionary<string,object>;
                if(palette==null || palette.Count!=5)return null;
                object dark;
                Color surface,foreground,border,hover;
                if(!palette.TryGetValue("dark",out dark) || !(dark is bool) ||
                   !ReadColor(palette,"background",out surface) || !ReadColor(palette,"foreground",out foreground) ||
                   !ReadColor(palette,"border",out border) || !ReadColor(palette,"hover",out hover))return null;
                result.Palette=new TrayPalette((bool)dark,surface,foreground,border,hover);
            }else{return null;}
            return result;
        }catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
    }

    static bool Equal(Dictionary<string,object> fields,string key,string text)
    {object value;return fields.TryGetValue(key,out value) && String.Equals(value as string,text,StringComparison.Ordinal);}

    static bool ReadColor(Dictionary<string,object> fields,string key,out Color color)
    {
        color=Color.Empty;
        object raw;
        if(!fields.TryGetValue(key,out raw) || !(raw is string))return false;
        return TrayPalette.TryColor((string)raw,out color);
    }
}

internal sealed class DesktopState
{
    public string server{get;set;}
    public string status{get;set;}
    public string version{get;set;}
    public bool startup{get;set;}
    public bool localActions{get;set;}
    public string[] activity{get;set;}
}

internal sealed class DesktopResult
{
    public string kind{get{return "malva-desktop-result";}}
    public string id{get;set;}
    public bool ok{get;set;}
    public DesktopState state{get;set;}
    public string error{get;set;}
}
