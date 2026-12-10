using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class WindowPlacement
{
    internal Rectangle Normal { get; private set; }
    internal bool Maximized { get; private set; }
    internal WindowPlacement(Rectangle normal, bool maximized) { Normal=normal; Maximized=maximized; }

    internal static WindowPlacement Read()
    {
        try {
            using(var key=Registry.CurrentUser.OpenSubKey(LyraelDesktop.Settings))
                return Parse(key==null?"":Convert.ToString(key.GetValue("WindowPlacement",""),CultureInfo.InvariantCulture));
        } catch { return null; }
    }

    internal void Save()
    {
        try{
            using(var key=Registry.CurrentUser.CreateSubKey(LyraelDesktop.Settings))
                key.SetValue("WindowPlacement",String.Join(",",new[]{Normal.X,Normal.Y,Normal.Width,Normal.Height,Maximized?1:0}.Select(x=>x.ToString(CultureInfo.InvariantCulture))));
        }catch{}
    }

    internal static WindowPlacement Parse(string record)
    {
        var parts=(record??"").Split(',');
        if(parts.Length!=5)return null;
        var values=new int[5];
        for(int i=0;i<5;i++)
            if(!Int32.TryParse(parts[i],NumberStyles.Integer,CultureInfo.InvariantCulture,out values[i]))return null;
        if(Math.Abs((long)values[0])>65536 || Math.Abs((long)values[1])>65536 ||
           values[2]<160 || values[2]>16384 || values[3]<100 || values[3]>16384 || values[4]<0 || values[4]>1)return null;
        return new WindowPlacement(new Rectangle(values[0],values[1],values[2],values[3]),values[4]==1);
    }

    internal static Rectangle Fit(Rectangle desired, Rectangle[] monitors, Rectangle fallback)
    {
        Rectangle area=fallback;
        long best=0;
        foreach(Rectangle m in monitors){
            Rectangle overlap=Rectangle.Intersect(m,desired);
            long visible=(long)overlap.Width*overlap.Height;
            if(visible>best){best=visible;area=m;}
        }
        int width=Math.Min(desired.Width,area.Width),height=Math.Min(desired.Height,area.Height);
        if(best==0)return new Rectangle(area.X+(area.Width-width)/2,area.Y+(area.Height-height)/2,width,height);
        return new Rectangle(Math.Max(area.X,Math.Min(desired.X,area.Right-width)),
            Math.Max(area.Y,Math.Min(desired.Y,area.Bottom-height)),width,height);
    }

    internal static bool SelfTest()
    {
        var p=Parse("-1700,30,1220,780,1");
        if(p==null || !p.Maximized || Parse("999999999,0,500,700,1")!=null || Parse("")!=null || Parse("0,0,5,7,1")!=null)return false;
        var left=new Rectangle(-1920,0,1920,1040);
        var main=new Rectangle(0,0,1920,1040);
        return Fit(p.Normal,new[]{left,main},main)==p.Normal &&
               main.Contains(Fit(p.Normal,new[]{main},main)) &&
               Fit(new Rectangle(1400,800,1024,768),new[]{main},main)==new Rectangle(896,272,1024,768);
    }
}
