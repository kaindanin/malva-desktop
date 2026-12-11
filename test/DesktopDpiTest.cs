using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class DesktopDpiTest
{
    static readonly IntPtr PerMonitorV2=new IntPtr(-4);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool AreDpiAwarenessContextsEqual(IntPtr left,IntPtr right);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    internal static async Task Verify(Form host)
    {
        uint nativeDpi=GetDpiForWindow(host.Handle);
        var context=GetWindowDpiAwarenessContext(host.Handle);
        if(!AreDpiAwarenessContextsEqual(context,PerMonitorV2))
            throw new InvalidOperationException("Host did not retain PerMonitorV2 (Windows returned DPI "+nativeDpi+
                ", bitmap-scaled/unaware = "+AreDpiAwarenessContextsEqual(context,new IntPtr(-1))+").");
        var web=FindWebView(host);
        if(web==null || web.CoreWebView2==null || Math.Abs(web.ZoomFactor-1)>0.001)
            throw new InvalidOperationException("The production WebView must be available at its default page zoom.");
        // WinForms does not expose its Controller publicly. Only this fixture
        // uses the pinned SDK's field to simulate a differing monitor scale
        // without changing Windows display settings or installing a driver.
        var controller=typeof(WebView2).GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
            .Where(x=>x.FieldType==typeof(CoreWebView2Controller)).Select(x=>x.GetValue(web))
            .OfType<CoreWebView2Controller>().Single();
        if(!controller.ShouldDetectMonitorScaleChanges)
            throw new InvalidOperationException("WebView2 should detect the actual monitor scale on its own.");
        double original=controller.RasterizationScale;
        if(nativeDpi<96 || original<=0)
            throw new InvalidOperationException("Invalid native window DPI or WebView2 raster scale.");
        Console.WriteLine("Passed: native Malva window uses PerMonitorV2, actual Windows DPI: "+nativeDpi+
            ", WebView2 tracks monitor scale: "+original.ToString("0.##",CultureInfo.InvariantCulture));
        try{
            await web.CoreWebView2.ExecuteScriptAsync("(()=>{const mark=document.createElement('div');"+
                "mark.id='qa-dpi-sample'; mark.style.cssText='position:fixed;inset:0 auto auto 0;width:24px;height:24px;"+
                "background:rgb(255,17,68);z-index:2147483647;pointer-events:none'; document.body.append(mark); })()");
            await CheckRaster(web,original,"automatic monitor scale");
            controller.ShouldDetectMonitorScaleChanges=false;
            foreach(double scale in new[]{1.0,1.5}){
                controller.RasterizationScale=scale;
                await CheckRaster(web,scale,"isolated controller scale");
            }
        }finally{
            controller.RasterizationScale=original;
            controller.ShouldDetectMonitorScaleChanges=true;
        }
        await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('qa-dpi-sample')?.remove()");
    }

    static async Task CheckRaster(WebView2 web,double scale,string detail)
    {
        double dpr=0;
        for(int n=0;n<40;n++){
            dpr=Double.Parse(await web.CoreWebView2.ExecuteScriptAsync("window.devicePixelRatio"),CultureInfo.InvariantCulture);
            if(Math.Abs(dpr-scale)<0.001)break;
            await Task.Delay(100);
        }
        if(Math.Abs(dpr-scale)>=0.001 || Math.Abs(web.ZoomFactor-1)>0.001)
            throw new InvalidOperationException("Rasterization differs from the monitor scale or page zoom changed.");
        // Wait for the first frame at the new controller scale before reading a PNG.
        await Task.Delay(250);
        int width=(int)Math.Round(24*scale);
        using(var stream=new MemoryStream()){
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            stream.Position=0;
            using(var image=new Bitmap(stream)){
                int color=Color.FromArgb(255,17,68).ToArgb();
                // A fractional last pixel may be blended on unusual custom Windows scales.
                int full=(int)Math.Floor(24*scale);
                Color inside=image.GetPixel(full-1,4),outside=image.GetPixel((int)Math.Ceiling(24*scale),4);
                if(inside.ToArgb()!=color || outside.ToArgb()==color)
                    throw new InvalidOperationException("Captured physical pixels do not follow the requested raster scale: "+
                        image.Width+"x"+image.Height+" expected edge: "+width+", inside "+inside+", outside "+outside);
            }
        }
        Console.WriteLine("Passed: WebView2 renders the 24 CSS-pixel sample into "+width+
            " sharp physical pixels at "+(100*scale).ToString("0.#",CultureInfo.InvariantCulture)+"% ("+detail+"), page zoom still 100%");
    }

    static WebView2 FindWebView(Control parent)
    {
        foreach(Control item in parent.Controls){
            var web=item as WebView2??FindWebView(item);
            if(web!=null)return web;
        }
        return null;
    }
}
