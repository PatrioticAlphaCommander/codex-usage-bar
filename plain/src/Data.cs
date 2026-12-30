using System;
using System.Globalization;
using System.Threading.Tasks;

namespace CodexUsageBar {
sealed class Metric {
    internal string Value="—", Meta="", Status="unknown", Time="";
    internal bool Has { get { return Value.Length>0 && Value!="—"; } }
    internal bool Old { get { return Status=="failed" || Status=="stale" || Status=="waiting" && Has; } }
    internal void CheckLimit(DateTimeOffset now) {
        decimal v;
        if (!Decimal.TryParse(Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v) || v<0 || v>100) {
            Value="—"; Meta=""; Status="unknown"; return;
        }
        DateTimeOffset t;
        if (Status=="live" && (!DateTimeOffset.TryParse(Time,out t) || (now-t).TotalSeconds>120 || t>now.AddSeconds(2))) Status="stale";
        if (Meta.StartsWith("重置 ")) Meta=Meta.Substring(3);
        if (String.IsNullOrWhiteSpace(Meta)) Meta="未知";
    }
    internal static Metric FromLimit(double? n,long epoch,DateTimeOffset? updated,string state,DateTimeOffset now,bool weekly) {
        if (!n.HasValue || epoch<1 || !updated.HasValue) return new Metric();
        DateTimeOffset date=DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime();
        var item=new Metric {
            Value=weekly?Math.Truncate(n.Value).ToString("0",CultureInfo.InvariantCulture):n.Value.ToString("0.#",CultureInfo.InvariantCulture),
            Time=updated.Value.ToString("o"),Meta=date.ToString("M月d日 HH:mm",CultureInfo.InvariantCulture),
            Status=now>=date?"waiting":state=="ok"?"live":"failed"
        };
        item.CheckLimit(now); return item;
    }
}

sealed class Reading {
    internal Metric Week=new Metric(), Five=new Metric(), Today=new Metric(), Price=new Metric(),
        Input=new Metric(),Output=new Metric(),Cache=new Metric(),InRate=new Metric(),OutRate=new Metric();
    internal bool Pending=true, Failed;
    internal static Reading Official(Quota q,DateTimeOffset now) {
        return new Reading { Pending=q.Updated==default(DateTimeOffset) && q.Error.Length==0,
            Failed=q.Error.Length!=0, Week=Metric.FromLimit(q.Week,q.WeekReset,q.WeekUpdated,q.WeekStatus,now,true),
            Five=Metric.FromLimit(q.Five,q.FiveReset,q.FiveUpdated,q.FiveStatus,now,false) };
    }
    internal bool Previous;
    internal string LocalNote="正在统计今日用量", Hint="", SpeedNote="统计中";
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    internal static string Short(double n,bool rate=false) {
        string suffix="";
        if(n>=1000000000){n/=1000000000;suffix="B";}
        else if(n>=1000000){n/=1000000;suffix="M";}
        else if(n>=1000){n/=1000;suffix="K";}
        if(rate && n>0 && n<.05)return "<0.1";
        return n.ToString(rate?"0.#":suffix==""?"0":"0.###",Inv)+suffix;
    }
    internal static Metric Value(string value,string meta="") {
        return new Metric{Value=value,Meta=meta,Status=value=="—"?"unknown":"live"};
    }
    internal void Apply(UsageSnapshot s,DateTimeOffset now) {
        if(s==null)return;
        SpeedNote="暂无轮次";
        if(s.Failed || s.Missing) {LocalNote=s.Failed?"用量读取失败，稍后重试":"未找到本机 Codex 日志";return;}
        LocalNote=s.Partial?"部分日志未计入":"";
        Counts t=s.Today;
        string label=Pricing.Base(s.Model);
        if(label.StartsWith("gpt-"))label=label.Substring(4);
        label=Inv.TextInfo.ToTitleCase(label.Replace('-',' '));
        if(label!="")label+=" · "+(s.Tier==""?"标准估算":Inv.TextInfo.ToTitleCase(s.Tier));
        if(s.Calls>0 || !s.Partial) {
            Today=Value(Short(t.Total));
            Input=Value(Short(t.Input),"普通 "+(t.ReadKnown?Short(t.Input-t.Read-t.Write):"—"));
            Output=Value(Short(t.Output),"推理 "+(t.ReasonKnown?Short(t.Reason):"—"));
            Cache=Value(t.ReadKnown?Short(t.Read):"—","命中率 "+(t.ReadKnown && t.Input>0?(100m*t.Read/t.Input).ToString("0.00",Inv)+"%":"—"));
            bool incomplete=s.Unpriced>0 || s.Partial;
            string usd=s.Cost>=100000?Short((double)s.Cost,true):s.Cost.ToString("0.00",Inv);
            string amount=s.Cost>0 && s.Cost<.01m?"<$0.01":"≈$"+usd;
            if(incomplete)amount="≥$"+(Math.Floor(s.Cost*100m)/100m).ToString("0.00",Inv);
            Price=Value(s.Calls>0 && s.Unpriced==s.Calls?"待计价":amount,label);
            if(s.Unpriced>0)LocalNote=(s.Partial?"部分日志缺失  ":"")+s.Unpriced+" 条未计价";
            Hint="本机今日 "+t.Total.ToString("N0",Inv)+" Token，"+s.Calls+" 条记录"+
                 "\nAPI 等效费用按美元估算"+(s.Assumed>0?"，"+s.Assumed+" 条采用标准档":"")+
                 (s.Unpriced>0?"，"+s.Unpriced+" 条未计价":"");
        }
        if(!s.HasTurn)return;
        Previous=s.Closed;
        string progress=(s.Inherited?"≥":"")+s.Turns+" 轮";
        string step=s.Steps>0?s.Steps+" 步":s.Closed?"无用量记录":"等待首步";
        double seconds=s.Elapsed(now);
        bool stale=!s.Closed && now-s.Last>=TimeSpan.FromMinutes(15);
        bool valid=!s.TurnBad && !stale && s.Steps>0 && seconds>0;
        SpeedNote=valid?"":stale?"未更新":s.TurnBad?"不完整":s.Closed?"无记录":"等待中";
        InRate=Value(valid?Short(s.Turn.Input/seconds,true):"—","对话 "+progress);
        OutRate=Value(valid?Short(s.Turn.Output/seconds,true):"—",(s.Closed?"上轮 ":"本轮 ")+step);
        Hint+="\n桌面对话"+(s.Closed?"上轮":"本轮")+"均速，含工具等待，单位为 Token/秒"+
            "\n并行时优先跟踪已有用量记录的活跃轮次";
    }
}

sealed class Feed:IDisposable {
    internal Reading Current=new Reading();
    readonly LocalUsage ledger=new LocalUsage(Program.Home);
    readonly Rpc rpc=new Rpc();
    Quota quota=new Quota();
    UsageSnapshot stats;
    DateTimeOffset nextQuery,nextScan,nextPaint;
    bool querying,scanning,closed;
    int failures;
    public void Poll(DateTimeOffset now) {
        if(closed)return;
        if(!querying && now>=nextQuery)Query();
        if(!scanning && now>=nextScan)Scan();
        if(now<nextPaint)return;
        nextPaint=now.AddMilliseconds(720);
        Current=Reading.Official(quota,now);
        if(stats!=null && (stats.Failed || (stats.Day==now.ToLocalTime().ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) &&
            stats.Zone==TimeZoneInfo.Local.Id)))Current.Apply(stats,now);
    }
    async void Scan() {
        scanning=true;
        try {
            stats=await Task.Run(delegate {
                TimeZoneInfo.ClearCachedData();
                return ledger.Scan(DateTimeOffset.UtcNow,TimeZoneInfo.Local);
            });
        } catch(Exception) { stats=new UsageSnapshot{Failed=true}; }
        finally {scanning=false;nextScan=DateTimeOffset.UtcNow.AddMilliseconds(800);nextPaint=default(DateTimeOffset);}
    }
    async void Query() {
        querying=true;
        bool retry=false;
        try {
            quota=await rpc.ReadQuota(quota);
            failures=0;nextQuery=DateTimeOffset.UtcNow.AddSeconds(45);
        } catch {
            if(closed)return;
            quota.MarkFetchFailed();quota.Error="读取失败";
            nextQuery=DateTimeOffset.UtcNow.AddSeconds(QuotaNetwork.RetrySeconds(++failures));
            retry=true;
        }
        if(retry)await Task.Run(()=>rpc.Dispose());
        querying=false;nextPaint=default(DateTimeOffset);
    }
    public void Dispose(){closed=true;rpc.Dispose();}
}
}
