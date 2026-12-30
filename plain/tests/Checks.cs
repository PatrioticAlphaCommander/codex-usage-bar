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
        return new Reading {FromHud=true,Pending=false,Week=Item("64","9月18日 20:30"),
            Price=Item("≈$8.72","示例模型 · 标准"),Today=Item("12.480M",""),
            Cache=Item("10.336M","命中率 85.00%"),Input=Item("12.160M","普通 1.824M"),
            Output=Item("320.000K","推理 80.000K"),InRate=Item("1.6K","对话 16 轮"),OutRate=Item("42","本轮 5 步")};
    }
    static Reading Standalone() {
        return new Reading {Pending=false, Week=Item("64","9月18日 20:30"),Five=Item("82","9月13日 22:00")};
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
            tile(Standalone(),Mode.Summary,24,57,"独立运行");
            tile(Standalone(),Mode.Line,24,212,"单行周额度");
            tile(s,Mode.Details,396,57,"接入兼容 HUD 后展开");
            board.Save(Path.Combine(Program.Root,"preview.png"),ImageFormat.Png);
        }
    }
    static void SnapshotTests() {
        var now=DateTimeOffset.Now;
        var owner=new IntPtr(60);
        var sample=Sample();
        Func<bool,int,int,string,object> make=(demo,pid,age,date)=>new {
            kind="codex-hud-live-status-v1",demo=demo,
            stage=new{phase="running"},target=new{pid=pid,ownerHwnd=60},
            view=new{kind="codex-hud-usage-v3",demo=demo,date=date,timeZone=TimeZoneInfo.Local.Id,
                generatedAtUtc=now.AddSeconds(-age).ToString("o"),
                nodes=new{week=new{value=sample.Week.Value,status="live",meta="重置 "+sample.Week.Meta,sourceUpdatedUtc=now.ToString("o")},
                    today=new{value=sample.Today.Value,status="live"}}}};
        string today=now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        Func<object,Reading> parse=obj=>Reading.Decode(Json.Parse(Json.Encode(obj)),now,10,owner);
        var valid=parse(make(false,10,1,today));
        Need(valid.FromHud && valid.Week.Value==sample.Week.Value && valid.Today.Value==sample.Today.Value,"valid source");
        Need(parse(make(true,10,1,today))==null,"fixture leaked into live data");
        Need(parse(make(false,11,1,today))==null,"wrong client");
        Need(parse(make(false,10,7,today))==null,"old file");
        Need(!parse(make(false,10,1,"2000-01-01")).Today.Has,"yesterday's totals");
    }
    [STAThread] static int Main(string[] args) {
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
        SnapshotTests();
        var s=Sample(); var wide=Sample();
        wide.Week=Item("100","12月31日 23:59");
        wide.Today=Item("999.999M",""); wide.Price=Item("≈$1,234.50","");
        wide.Input=Item("999.999M","普通 999.999M");wide.Output=Item("999.999M","推理 999.999M");
        wide.Cache=Item("999.999M","命中率 100.00%");
        wide.InRate=Item("999.9K","对话 ≥321 轮"); wide.OutRate=Item("999.9K","本轮 ≥120 步");
        var old=Sample(); old.Week.Status="failed"; old.Today.Status="stale"; old.Price.Status="partial";
        var zero=Sample();zero.Week.Value="0";
        var missing=new Reading { FromHud=true,Pending=false };
        var single=Standalone(); single.Five=new Metric();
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
        var obs=Placement.Obstacles(host,1,null,original);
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
