using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

internal enum LocalActionMode { Disabled=0, Ask=1, Direct=2 }

internal static class LocalActionConsent
{
    internal const string RegistryName="LocalActions";
    internal const string SetMode="setLocalActionMode";
    const string ClickKind="malva-local-action-click";

    internal static LocalActionMode FromStored(object raw)
    {return raw is int && (int)raw>=0 && (int)raw<=2 ? (LocalActionMode)(int)raw : LocalActionMode.Disabled;}

    internal static bool TryParse(string value,out LocalActionMode mode)
    {
        switch(value){
            case "disabled":mode=LocalActionMode.Disabled;return true;
            case "ask":mode=LocalActionMode.Ask;return true;
            case "direct":mode=LocalActionMode.Direct;return true;
            default:mode=LocalActionMode.Disabled;return false;
        }
    }

    internal static string Name(LocalActionMode mode)
    {return mode==LocalActionMode.Direct?"direct":mode==LocalActionMode.Ask?"ask":"disabled";}

    internal static bool TryChange(LocalActionMode before,LocalActionMode next,Func<bool> confirm,Action<LocalActionMode> save)
    {
        if(next<LocalActionMode.Disabled || next>LocalActionMode.Direct)return false;
        if(next==before)return true;
        if(next>before && !confirm())return false;
        save(next);
        return true;
    }

    internal static bool Open(LocalActionMode mode,bool clicked,Func<bool> confirm,Func<bool> launch)
    {
        if(mode!=LocalActionMode.Ask && mode!=LocalActionMode.Direct)return false;
        if(!(clicked && mode==LocalActionMode.Direct) && !confirm())return false;
        return launch();
    }

    // Installed before page scripts, with a window-specific nonce kept in the closure.
    // Old or unmarked protocol links run only through the confirmation path.
    internal static string ClickScript(string token,string origin)
    {
        var encode=new JavaScriptSerializer();
        return @"(() => {
  if (window !== window.top || location.origin !== "+encode.Serialize(origin)+@" || typeof chrome?.webview?.postMessage !== 'function') return;
  const post=chrome.webview.postMessage.bind(chrome.webview);
  window.addEventListener('click', ev => {
    if (!ev.isTrusted || ev.defaultPrevented || ev.button !== 0 || ev.ctrlKey || ev.metaKey || ev.shiftKey || ev.altKey ||
        !/^\/gui\/?$/.test(location.pathname) || !(ev.target instanceof Element)) return;
    const link=ev.target.closest('a[data-malva-local-action]');
    if (!link || link.hasAttribute('target') || link.hasAttribute('download')) return;
    const intent=link.getAttribute('href');
    if (intent !== 'lyrael-local:open-notepad' && intent !== 'lyrael-local:open-calculator') return;
    ev.preventDefault();
    ev.stopImmediatePropagation();
    post({kind:'"+ClickKind+@"',token:"+encode.Serialize(token)+@",intent});
  },true);
})();";
    }

    internal static string ReadClick(string json,string token)
    {
        if(String.IsNullOrEmpty(json) || json.Length>256 || token==null || json.IndexOf(token,StringComparison.Ordinal)<0)return null;
        try{
            var fields=new JavaScriptSerializer{MaxJsonLength=256,RecursionLimit=3}.DeserializeObject(json)
                as Dictionary<string,object>;
            object kind,nonce,intent;
            if(fields!=null && fields.Count==3 && fields.TryGetValue("kind",out kind) && (kind as string)==ClickKind &&
               fields.TryGetValue("token",out nonce) && (nonce as string)==token && fields.TryGetValue("intent",out intent) &&
               LyraelDesktop.AppFor(intent as string)!=null)return (string)intent;
        }catch(ArgumentException){}catch(InvalidOperationException){}
        return null;
    }

    internal static bool SelfTest()
    {
        const string prefix="{\"kind\":\"malva-desktop\",\"id\":\"consent-qa\",\"action\":\"setLocalActionMode\"";
        var parsed=DesktopRequest.Read(prefix+",\"mode\":\"direct\"}");
        if(parsed==null || parsed.LocalMode!=LocalActionMode.Direct ||
           DesktopRequest.Read(prefix+",\"mode\":true}")!=null ||
           DesktopRequest.Read(prefix+",\"mode\":\"DIRECT\"}")!=null ||
           DesktopRequest.Read(prefix+",\"mode\":\"direct\",\"value\":true}")!=null ||
           DesktopRequest.Read(prefix+"}")!=null ||
           FromStored(0)!=LocalActionMode.Disabled || FromStored(null)!=LocalActionMode.Disabled ||
           FromStored(1)!=LocalActionMode.Ask || FromStored("1")!=LocalActionMode.Disabled ||
           FromStored(2)!=LocalActionMode.Direct || FromStored(3)!=LocalActionMode.Disabled)return false;
        int prompts=0, launches=0;
        Func<bool> reject=()=>{prompts++;return false;};
        Func<bool> approve=()=>{prompts++;return true;};
        Func<bool> launch=()=>{launches++;return true;};
        LocalActionMode saved=LocalActionMode.Ask;
        Action<LocalActionMode> save=mode=>saved=mode;
        return !TryChange(saved,LocalActionMode.Direct,reject,save) && saved==LocalActionMode.Ask && prompts==1 &&
            TryChange(saved,LocalActionMode.Direct,approve,save) && saved==LocalActionMode.Direct && prompts==2 &&
            Open(saved,true,reject,launch) && prompts==2 && launches==1 &&
            !Open(saved,false,reject,launch) && prompts==3 && launches==1 &&
            TryChange(saved,LocalActionMode.Ask,reject,save) && saved==LocalActionMode.Ask && prompts==3 &&
            !Open(saved,true,reject,launch) && prompts==4 && launches==1 &&
            Open(saved,true,approve,launch) && prompts==5 && launches==2 &&
            TryChange(saved,LocalActionMode.Disabled,reject,save) && saved==LocalActionMode.Disabled &&
            !Open(saved,true,approve,launch) && prompts==5 && launches==2;
    }
}
