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
            if(result.Action=="get" || result.Action=="getUpdateStatus" || result.Action=="configure" || result.Action=="checkUpdate")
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
    public string version{get;set;}
    public string error{get;set;}
}

internal static class LegacyWebPalette
{
    internal const string Prefix="legacy-theme-";
    internal static string Script(string token)
    {
        return @"(() => {
  if (typeof chrome?.webview?.postMessage !== 'function') return;
  const root = document.documentElement;
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 1;
  const ctx = canvas.getContext('2d', { colorSpace: 'srgb', willReadFrequently: true });
  if (!ctx) return;
  const media = window.matchMedia('(prefers-color-scheme: dark)');
  let last = '', queued = false;
  function color(value, background) {
    if (!value || !CSS.supports('color', value)) return null;
    ctx.clearRect(0,0,1,1);
    if (background) {ctx.fillStyle=background;ctx.fillRect(0,0,1,1);}
    ctx.fillStyle=value;ctx.fillRect(0,0,1,1);
    const p=ctx.getImageData(0,0,1,1).data;
    if (p[3]!==255) return null;
    return '#' + Array.from(p.subarray(0,3),v=>v.toString(16).padStart(2,'0')).join('');
  }
  function sample() {
    queued=false;
    const css=getComputedStyle(root);
    const background=color(css.getPropertyValue('--color-surface').trim()) ??
      color(css.getPropertyValue('--color-bg-secondary').trim());
    if (!background) return;
    const foreground=color(css.getPropertyValue('--color-text').trim(),background);
    const border=color(css.getPropertyValue('--color-border').trim(),background);
    const hover=color(css.getPropertyValue('--color-bg-tertiary').trim(),background) ??
      color(css.getPropertyValue('--color-bg-secondary').trim(),background);
    if (!foreground || !border || !hover) return;
    const dark=root.classList.contains('dark') || root.dataset.theme==='dark' ||
      (!root.classList.contains('light') && root.dataset.theme!=='light' &&
       (css.colorScheme==='dark' || (css.colorScheme!=='light' && media.matches)));
    const theme={dark,background,foreground,border,hover};
    const next=JSON.stringify(theme);
    if (next!==last) {
      last=next;
      chrome.webview.postMessage({kind:'malva-desktop',id:'"+token+@"',action:'theme',theme});
    }
  }
  function plan() {if (!queued) {queued=true;requestAnimationFrame(sample);}}
  const observer=new MutationObserver(plan);
  observer.observe(root,{attributes:true,attributeFilter:['class','style','data-theme']});
  if (document.body) observer.observe(document.body,{attributes:true,attributeFilter:['class','style','data-theme']});
  media.addEventListener('change',plan);
  sample();
})();";
    }
}
