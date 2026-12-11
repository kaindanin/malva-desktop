using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

// A responsive GUI is independent of model generation and Ollama health.
internal sealed class ServerReachability
{
    const int FailuresToDisconnect=2;
    int failures;
    bool? stable;

    internal bool? Stable{get{return stable;}}
    internal string Status{get{return !stable.HasValue?"checking":stable.Value?"online":"offline";}}

    internal bool Observe(bool reachable)
    {
        if(reachable)failures=0;
        else if(++failures<FailuresToDisconnect){return false;}
        else failures=FailuresToDisconnect;
        if(stable==reachable)return false;
        stable=reachable;
        return true;
    }

    internal void Reset(){failures=0;stable=null;}

    internal static async Task<bool> ProbeAsync(Uri gui)
    {
        try{
            using(var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
            using(var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(5)})
            using(var request=new HttpRequestMessage(HttpMethod.Head,gui)){
                request.Headers.CacheControl=new CacheControlHeaderValue{NoCache=true,NoStore=true};
                using(var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead))
                    return response.IsSuccessStatusCode && response.Content.Headers.ContentType!=null &&
                        String.Equals(response.Content.Headers.ContentType.MediaType,"text/html",StringComparison.OrdinalIgnoreCase);
            }
        }catch(Exception){return false;}
    }

    internal static bool SelfTest()
    {
        var state=new ServerReachability();
        if(state.Observe(false) || state.Status!="checking" || !state.Observe(true) || state.Status!="online")return false;
        if(state.Observe(false) || state.Status!="online" || state.Observe(true) || state.Observe(false) || state.Status!="online")return false;
        if(!state.Observe(false) || state.Status!="offline" || state.Observe(false) || !state.Observe(true) || state.Status!="online")return false;
        state.Reset();
        return state.Status=="checking" && !state.Observe(false) && state.Observe(false) && state.Status=="offline";
    }
}
