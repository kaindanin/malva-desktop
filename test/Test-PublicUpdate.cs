using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

// Live integration check. Exercise the real updater in the built desktop assembly,
// without installing anything, reading any account data or clicking a dialog.
public static class PublicUpdateTest
{
    const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Static;

    static T Field<T>(object source,string name)
    { return (T)source.GetType().GetField(name).GetValue(source); }

    public static int Main(string[] args)
    {
        if(args.Length!=3) return 2;
        try {
            var a=Assembly.LoadFile(Path.GetFullPath(args[0]));
            var updater=a.GetType("LyraelUpdate",true);
            var newClient=updater.GetMethod("NewClient",Flags);
            var fetch=updater.GetMethod("Fetch",Flags);
            var decode=updater.GetMethod("Decode",Flags);
            var route= (string)updater.GetField("Api",Flags).GetRawConstantValue();
            string json;
            var old=Version.Parse(args[1]);
            var expected=Version.Parse(args[2]);
            using(var meta=(HttpClient)newClient.Invoke(null,null)) {
                meta.MaxResponseContentBufferSize=128*1024;
                using(var reply=((Task<HttpResponseMessage>)fetch.Invoke(null,new object[]{meta,new Uri(route),false})).GetAwaiter().GetResult()) {
                    if(reply.StatusCode!=HttpStatusCode.OK)throw new IOException("Expected a published stable release.");
                    json=reply.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                }
            }
            var offer=decode.Invoke(null,new object[]{json,old});
            if(offer==null || Field<Version>(offer,"Version")!=expected)
                throw new IOException("Expected release not found by desktop updater.");
            if(decode.Invoke(null,new object[]{json,expected})!=null)
                throw new IOException("Latest release should not be offered again.");
            using(var assets=(HttpClient)newClient.Invoke(null,null)) {
                assets.MaxResponseContentBufferSize=16*1024*1024;
                using(var reply=((Task<HttpResponseMessage>)fetch.Invoke(null,new object[]{assets,Field<Uri>(offer,"Download"),true})).GetAwaiter().GetResult()) {
                    reply.EnsureSuccessStatusCode();
                    var bytes=reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    using(var sha=SHA256.Create()) {
                        string actual=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
                        if(bytes.Length!=Field<int>(offer,"Length") || actual!=Field<string>(offer,"Hash"))
                            throw new IOException("Downloaded installer size or SHA-256 does not match.");
                    }
                }
            }
            Console.WriteLine("Passed: real updater TLS, release metadata, version, HTTPS download and SHA-256: "+expected);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
