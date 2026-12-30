using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace CodexUsageBar {
static class Checks {
    static int tested;
    static void Need(bool condition,string message) {
        tested++;
        if (!condition) throw new InvalidOperationException(message);
    }
    static Metric Item(string value,string meta) {
        return new Metric {Value=value,Meta=meta,Status="live",Time=DateTimeOffset.UtcNow.ToString("o")};
    }
    static Reading Sample() {
        return new Reading {Pending=false,LocalNote="",SpeedNote="",Week=Item("64","9月18日 20:30"),
            Price=Item("≈$8.72","示例模型 · 标准"),Today=Item("12.480M",""),
            Cache=Item("10.336M","命中率 85.00%"),Input=Item("12.160M","普通 1.824M"),
            Output=Item("320.000K","推理 80.000K"),InRate=Item("1.6K","对话 16 轮"),OutRate=Item("42","本轮 5 步")};
    }
    static Reading Standalone() {
        var data=Sample(); data.Five=Item("82","9月13日 22:00");return data;
    }
    static int Draw(Reading data,Mode mode,float scale,string path) {
        var page=new PanelLayout(data,mode,scale);
        using (var bitmap=new Bitmap(page.Size.Width,page.Size.Height)) {
            using (var g=Graphics.FromImage(bitmap)) page.Paint(g);
            if (path!=null && page.Clipped>0) bitmap.Save(Path.Combine(Program.Root,path+".png"),ImageFormat.Png);
            foreach (var cell in page.Cells)
                Need(new Rectangle(Point.Empty,page.Size).Contains(cell.Box),"cell outside "+path);
            if (page.Clipped!=0) Console.WriteLine("Overflow: {0} {1} {2}x ({3})",path,mode,scale,page.Clipped);
            return page.Clipped;
        }
    }
    static void Preview(Reading s) {
        using (var board=new Bitmap(756,348))
        using (var g=Graphics.FromImage(board))
        using (var face=new Font("Microsoft YaHei UI",20,FontStyle.Regular,GraphicsUnit.Pixel)) {
            g.Clear(Color.FromArgb(243,244,246));
            Action<Reading,Mode,int,int,string> tile=(data,mode,x,y,title)=>{
                var page=new PanelLayout(data,mode,1.5f);
                System.Windows.Forms.TextRenderer.DrawText(g,title,face,new Point(x-3,y-36),Color.FromArgb(51,53,57),Color.FromArgb(243,244,246));
                using(var bitmap=new Bitmap(page.Size.Width,page.Size.Height)) {
                    using(var draw=Graphics.FromImage(bitmap)) page.Paint(draw);
                    g.DrawImageUnscaled(bitmap,x,y);
                }
            };
            tile(s,Mode.Summary,24,57,"默认显示");
            tile(Standalone(),Mode.Line,24,240,"单行周额度");
            tile(s,Mode.Details,396,57,"单击展开");
            board.Save(Path.Combine(Program.Root,"preview.png"),ImageFormat.Png);
        }
    }
    [STAThread] static int Main(string[] args) {
        try {return Run(args);}
        catch(Exception e) { Console.Error.WriteLine(e.GetType().Name+" "+e.Message);return 1; }
    }
    static int Run(string[] args) {
        Program.Init();
        if (args.Length==1 && args[0]=="--official") {
            using(var rpc=new Rpc()) {
                var r=Reading.Official(rpc.ReadQuota().GetAwaiter().GetResult(),DateTimeOffset.Now);
                Console.WriteLine("weekly={0}, fiveHour={1}, weeklyState={2}",r.Week.Has,r.Five.Has,r.Week.Status);
                Need(r.Week.Has,"weekly unavailable");
                Need(Draw(r,Mode.Summary,1,null)==0,"official layout");
            }
            return 0;
        }
        UsageTests.Run();
        var s=Sample(); var wide=Sample();
        wide.Week=Item("100","12月31日 23:59");
        wide.Today=Item("999.999M",""); wide.Price=Item("≈$1,234.50","");
        wide.Input=Item("999.999M","普通 999.999M");wide.Output=Item("999.999M","推理 999.999M");
        wide.Cache=Item("999.999M","命中率 100.00%");
        wide.InRate=Item("999.9K","对话 ≥321 轮"); wide.OutRate=Item("999.9K","本轮 ≥120 步");
        var old=Sample(); old.Week.Status="failed"; old.Today.Status="stale"; old.LocalNote="部分日志未计入";old.Previous=true;
        var zero=Sample();zero.Week.Value="0";
        var missing=new Reading { Pending=false };
        var single=Standalone(); single.Five=new Metric();single.Previous=true;
        var dual=Standalone(); dual.Five=Item("99.9","12月31日 23:59");
        int clipped=0;
        foreach (float scale in new[]{1f,1.25f,1.5f,1.75f,2f}) {
            foreach (Mode mode in Enum.GetValues(typeof(Mode))) {
                string label=mode.ToString()+"-"+(int)(100*scale);
                clipped+=Draw(s,mode,scale,label);
                clipped+=Draw(wide,mode,scale,"wide-"+label);
                clipped+=Draw(old,mode,scale,"old-"+label);
                clipped+=Draw(zero,mode,scale,null);
                clipped+=Draw(missing,mode,scale,null);
                clipped+=Draw(new Reading(),mode,scale,null);
                clipped+=Draw(single,mode,scale,"weekly-"+label);
                clipped+=Draw(dual,mode,scale,"dual-"+label);
            }
        }
        var host=new Rectangle(0,0,1920,1080);
        var original=new Rectangle(1506,706,400,360);
        var obs=new[]{original};
        foreach(Mode mode in Enum.GetValues(typeof(Mode))) {
            var page=new PanelLayout(s,mode,1);
            Rectangle p=Placement.Find(host,page.Size,obs,14,new HudPosition{X=1,Y=1});
            Need(!p.IsEmpty && !p.IntersectsWith(original) && host.Contains(p),"old window covered");
            Need(Placement.Find(new Rectangle(0,0,170,90),page.Size,obs,14,null).IsEmpty,"narrow window");
        }
        var now=DateTimeOffset.Now;
        var expired=Metric.FromLimit(85,now.AddMinutes(-1).ToUnixTimeSeconds(),now,"ok",now,true);
        var stale=Metric.FromLimit(85,now.AddMinutes(1).ToUnixTimeSeconds(),now.AddMinutes(-3),"ok",now,true);
        Need(expired.Status=="waiting" && stale.Status=="stale","stale quota");
        Need(!new PanelLayout(missing,Mode.Summary,1).Cells.Any(c=>c.Text=="0%"),"unknown quota");
        Need(new PanelLayout(zero,Mode.Summary,1).Cells.Any(c=>c.Text=="0%"),"valid zero quota");
        Need(new PanelLayout(old,Mode.Line,1).Cells.Any(c=>c.Text=="上次结果"),"old quota");
        Need(clipped==0,"unfitted text cells: "+clipped);
        Preview(s);
        Console.WriteLine("PASS: {0} assertions, 120 render cases",tested);
        return 0;
    }
}
}
