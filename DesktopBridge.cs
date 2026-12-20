using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class DesktopRequest
{
    internal string Id, Action, Revision;
    internal bool Value, CurrentChat;
    internal LocalActionMode LocalMode;
    internal string Initials, ChatTitle, Sender, Preview;
    internal byte[] Avatar;
    internal TrayPalette Palette;

    internal static DesktopRequest Read(string json)
    {
        if(String.IsNullOrEmpty(json) || json.Length>ChatNotice.MaxBridgeJson)return null;
        try{
            var fields=new JavaScriptSerializer{MaxJsonLength=ChatNotice.MaxBridgeJson,RecursionLimit=5}.DeserializeObject(json)
                as Dictionary<string,object>;
            if(fields==null || !Equal(fields,"kind","malva-desktop"))return null;
            object id,action;
            if(!fields.TryGetValue("id",out id) || !(id is string) ||
               !Regex.IsMatch((string)id,@"\A[A-Za-z0-9_-]{1,64}\z",RegexOptions.CultureInvariant) ||
               !fields.TryGetValue("action",out action) || !(action is string))return null;
            var result=new DesktopRequest{Id=(string)id,Action=(string)action};
            if(result.Action==ChatNotice.Action)return ReadChatNotice(fields,result);
            if(json.Length>1024)return null;
            if(result.Action=="get" || result.Action=="getUpdateStatus" || result.Action=="configure" || result.Action=="checkUpdate" || result.Action=="voiceLink")
                return fields.Count==3?result:null;
            if(fields.Count!=4)return null;
            object payload;
            if(result.Action=="setStartup" || result.Action=="setLocalActions"){
                if(!fields.TryGetValue("value",out payload) || !(payload is bool))return null;
                result.Value=(bool)payload;
            }else if(result.Action==LocalActionConsent.SetMode){
                if(!fields.TryGetValue("mode",out payload) ||
                   !LocalActionConsent.TryParse(payload as string,out result.LocalMode))return null;
            }else if(result.Action==MemoryVoteNotice.Action){
                if(!fields.TryGetValue("revision",out payload) || !MemoryVoteNotice.ValidRevision(payload as string))return null;
                result.Revision=(string)payload;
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

    static DesktopRequest ReadChatNotice(Dictionary<string,object> fields,DesktopRequest result)
    {
        if(fields.Count<5 || fields.Count>8)return null;
        object revision, current, avatar, initials, preview;
        if(!fields.TryGetValue("revision",out revision) || !MemoryVoteNotice.ValidRevision(revision as string) ||
           !fields.TryGetValue("current",out current) || !(current is bool))return null;
        int expected=5;
        if(fields.TryGetValue("avatar",out avatar)){
            expected++;
            if(!ChatNotice.ReadAvatar(avatar as string,out result.Avatar))return null;
        }
        if(fields.TryGetValue("initials",out initials)){
            expected++;
            if(!ChatNotice.ValidInitials(initials as string))return null;
            result.Initials=(string)initials;
        }
        if(fields.TryGetValue("preview",out preview)){
            expected++;
            var details=preview as Dictionary<string,object>;
            object title,sender,text;
            if(details==null || details.Count!=3 || !details.TryGetValue("chat",out title) ||
               !details.TryGetValue("sender",out sender) || !details.TryGetValue("text",out text) ||
               !ChatNotice.ValidText(title as string,80) || !ChatNotice.ValidText(sender as string,60) ||
               !ChatNotice.ValidText(text as string,170))return null;
            result.ChatTitle=(string)title;result.Sender=(string)sender;result.Preview=(string)text;
        }
        if(fields.Count!=expected)return null;
        result.Revision=(string)revision;
        result.CurrentChat=(bool)current;
        return result;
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


internal enum MemoryVoteDecision { Invalid, Duplicate, RateLimited, Show }

internal sealed class MemoryVoteNotice
{
    internal const string Action="notifyMemoryVotes";
    internal const string RateLimitError="memory-vote-rate-limited";
    internal const string Title="Malva";
    internal const string Body="Hay una votación de recuerdos pendiente. Pulsa para revisarla.";
    static readonly string[] Phrases={
        "Tengo una votación pendiente para ti. ¿La revisamos?",
        "Hay un recuerdo compartido por revisar. Te llevo a la votación.",
        "Cuando puedas, echa un vistazo: queda una votación de recuerdos pendiente."
    };
    internal static string Message(string revision)
    {return ValidRevision(revision)?Phrases[Convert.ToInt32(revision.Substring(0,2),16)%Phrases.Length]:Body;}
    static readonly Regex RevisionPattern=new Regex(@"\A[0-9a-f]{64}\z",RegexOptions.CultureInvariant);
    readonly TimeSpan quietPeriod;
    readonly HashSet<string> shown=new HashSet<string>(StringComparer.Ordinal);
    readonly Queue<string> sequence=new Queue<string>();
    TimeSpan? lastShown;

    internal MemoryVoteNotice(TimeSpan? quietPeriod=null){this.quietPeriod=quietPeriod??TimeSpan.FromMinutes(1);}

    internal static bool ValidRevision(string revision)
    {return revision!=null && revision.Length==64 && RevisionPattern.IsMatch(revision);}

    // On startup, remember the most recently displayed revision without suppressing a newer one.
    internal void Remember(string revision)
    {
        if(!ValidRevision(revision) || !shown.Add(revision))return;
        sequence.Enqueue(revision);
        if(sequence.Count>128)shown.Remove(sequence.Dequeue());
    }

    internal MemoryVoteDecision Decide(string revision, TimeSpan now)
    {
        if(!ValidRevision(revision))return MemoryVoteDecision.Invalid;
        if(shown.Contains(revision))return MemoryVoteDecision.Duplicate;
        if(lastShown.HasValue && now-lastShown.Value<quietPeriod)return MemoryVoteDecision.RateLimited;
        return MemoryVoteDecision.Show;
    }

    internal void Shown(string revision,TimeSpan now)
    {Remember(revision);lastShown=now;}

    internal static bool SelfTest()
    {
        var old=new string('a',64);
        var next=new string('1',64);
        var third=new string('e',64);
        var t=TimeSpan.FromHours(1);
        var native=new MemoryVoteNotice();
        native.Remember(old);
        if(native.Decide(old,t)!=MemoryVoteDecision.Duplicate ||
           native.Decide(next,t)!=MemoryVoteDecision.Show ||
           native.Decide(next.ToUpperInvariant().Replace('1','Z'),t)!=MemoryVoteDecision.Invalid)return false;
        native.Shown(next,t);
        if(native.Decide(next,t)!=MemoryVoteDecision.Duplicate ||
           native.Decide(third,t+TimeSpan.FromSeconds(59))!=MemoryVoteDecision.RateLimited ||
           native.Decide(third,t+TimeSpan.FromSeconds(60))!=MemoryVoteDecision.Show ||
           native.Decide(old,t+TimeSpan.FromSeconds(60))!=MemoryVoteDecision.Duplicate)return false;
        var prefix="{\"kind\":\"malva-desktop\",\"id\":\"vote-qa\",\"action\":\""+Action+"\"";
        var valid=prefix+",\"revision\":\""+old+"\"";
        var parsed=DesktopRequest.Read(valid+"}");
        return parsed!=null && parsed.Revision==old && parsed.Id=="vote-qa" && parsed.Action==Action &&
            DesktopRequest.Read(prefix+"}")==null &&
            DesktopRequest.Read(valid+",\"title\":\"not permitted\"}")==null &&
            DesktopRequest.Read(valid+",\"url\":\"https://example.net\"}")==null &&
            DesktopRequest.Read(valid+",\"body\":\"not permitted\"}")==null &&
            DesktopRequest.Read(valid+",\"count\":1}")==null &&
            DesktopRequest.Read(valid+",\"extra\":\""+new string('x',1050)+"\"}")==null &&
            DesktopRequest.Read(prefix+",\"revision\":17}")==null &&
            DesktopRequest.Read(prefix+",\"revision\":\""+old.ToUpperInvariant()+"\"}")==null &&
            DesktopRequest.Read(prefix+",\"revision\":\""+old+"1\"}")==null;
    }
}

internal sealed class DesktopState
{
    public string server{get;set;}
    public string status{get;set;}
    public string version{get;set;}
    public bool startup{get;set;}
    public bool localActions{get;set;}
    public string localActionMode{get;set;}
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
