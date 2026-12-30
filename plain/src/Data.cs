using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace CodexUsageBar {
sealed class Metric {
    internal string Value="—", Meta="", Status="unknown", Note="", Time="";
    internal bool Has { get { return Value.Length>0 && Value!="—"; } }
    internal bool Old { get { return Status=="failed" || Status=="stale" || Status=="waiting" && Has; } }
    internal string Text {
        get {
            if (!Has) return "—";
            if (Old) return "旧 "+Value;
            return Status=="partial" && !Value.StartsWith("≥") ? "部分 "+Value : Value;
        }
    }
    internal static string Field(object obj,string key) { return Json.Get(obj,key) as string ?? ""; }
    internal static Metric Read(object raw) {
        string value=Field(raw,"value");
        return new Metric { Value=String.IsNullOrWhiteSpace(value)?"—":value, Meta=Field(raw,"meta"),
            Status=Field(raw,"status"),Note=Field(raw,"statusText"),Time=Field(raw,"sourceUpdatedUtc") };
    }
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
    internal bool FromHud, Pending=true, Failed;
    internal static Reading Official(Quota q,DateTimeOffset now) {
        return new Reading { Pending=q.Updated==default(DateTimeOffset) && q.Error.Length==0,
            Failed=q.Error.Length!=0, Week=Metric.FromLimit(q.Week,q.WeekReset,q.WeekUpdated,q.WeekStatus,now,true),
            Five=Metric.FromLimit(q.Five,q.FiveReset,q.FiveUpdated,q.FiveStatus,now,false) };
    }
    internal static Reading Decode(object status, DateTimeOffset now, uint pid, IntPtr owner) {
        var target=Json.Get(status,"target");
        var view=Json.Get(status,"view");
        DateTimeOffset at;
        if (Metric.Field(status,"kind")!="codex-hud-live-status-v1" || !false.Equals(Json.Get(status,"demo")) ||
            !false.Equals(Json.Get(view,"demo")) || Metric.Field(view,"kind")!="codex-hud-usage-v3" ||
            Metric.Field(Json.Get(status,"stage"),"phase")!="running" ||
            Json.Num(Json.Get(target,"pid"))!=pid || Json.Num(Json.Get(target,"ownerHwnd"))!=owner.ToInt64() ||
            !DateTimeOffset.TryParse(Metric.Field(view,"generatedAtUtc"),out at) || (now-at).TotalSeconds>5 || at>now.AddSeconds(2)) return null;
        object nodes=Json.Get(view,"nodes");
        if (Json.Get(nodes,"week")==null) return null;
        var r=new Reading { FromHud=true, Pending=false, Week=Metric.Read(Json.Get(nodes,"week")) };
        r.Week.CheckLimit(now);
        if (Metric.Field(view,"date")==now.ToLocalTime().ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) &&
            Metric.Field(view,"timeZone")==TimeZoneInfo.Local.Id) {
            r.Today=Metric.Read(Json.Get(nodes,"today")); r.Price=Metric.Read(Json.Get(nodes,"cost0"));
            r.Input=Metric.Read(Json.Get(nodes,"dailyInput")); r.Output=Metric.Read(Json.Get(nodes,"dailyOutput"));
            r.Cache=Metric.Read(Json.Get(nodes,"cache")); r.InRate=Metric.Read(Json.Get(nodes,"consume"));
            r.OutRate=Metric.Read(Json.Get(nodes,"output"));
        }
        return r;
    }
}

// Read the running instance's public snapshot with delete sharing. Never block
// its atomic file replacement, touch the usage database or start the old HUD.
sealed class HudReader {
    internal string Session {get;private set;}
    internal int Pid {get;private set;}
    DateTime nextSearch;
    uint bound;
    static object ReadFile(string file) {
        using (var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
            if (f.Length>65536) throw new InvalidDataException();
            using (var r=new StreamReader(f,Encoding.UTF8)) return Json.Parse(r.ReadToEnd());
        }
    }
    internal void Locate(uint client) {
        if (bound==client && DateTime.UtcNow<nextSearch) return;
        bound=client; nextSearch=DateTime.UtcNow.AddSeconds(5);
        Session=null; Pid=0;
        foreach (Process p in Process.GetProcessesByName("CodexUsageBar")) using(p) {
            if (Session!=null) continue;
            try {
                string bin=Path.GetDirectoryName(p.MainModule.FileName);
                string state=Path.GetFullPath(Path.Combine(bin,"..","state"));
                object a=ReadFile(Path.Combine(state,"active-live.json"));
                if (Json.Num(Json.Get(a,"clientPid"))!=client) continue;
                string dir=Path.GetFullPath(Metric.Field(a,"session"));
                if (!String.Equals(Path.GetDirectoryName(dir),state,StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetFileName(dir).StartsWith("live-",StringComparison.Ordinal)) continue;
                Pid=p.Id; Session=dir;
            } catch (Exception) { /* A starting or closing instance can have no usable snapshot yet. */ }
        }
    }
    internal Reading Read(DateTimeOffset now, uint client, IntPtr owner) {
        if (Session==null) return null;
        try {
            object status=ReadFile(Path.Combine(Session,"live-status.json"));
            IntPtr h=new IntPtr(Json.Num(Json.Get(Json.Get(status,"target"),"hudHwnd")));
            uint id; Native.GetWindowThreadProcessId(h,out id);
            if (id!=Pid) return null;
            return Reading.Decode(status,now,client,owner);
        } catch (Exception) { return null; }
    }
}

// When used alone, request only account limits. Keep successful values marked
// as old on failure. A transient gap in the live file never starts another RPC.
sealed class Feed : IDisposable {
    internal readonly HudReader Hud=new HudReader();
    internal Reading Current=new Reading();
    Quota quota=new Quota();
    Rpc rpc;
    bool busy,closed;
    int failures;
    DateTimeOffset nextRead,nextQuery,noSnapshotSince;
    public void Poll(uint client,IntPtr owner,DateTimeOffset now) {
        if (closed || now<nextRead) return;
        nextRead=now.AddMilliseconds(700);
        Hud.Locate(client);
        Reading live=Hud.Read(now,client,owner);
        if (live!=null) {
            noSnapshotSince=default(DateTimeOffset);
            Current=live;
            if (!busy && rpc!=null) Release();
            return;
        }
        if (noSnapshotSince==default(DateTimeOffset)) noSnapshotSince=now;
        if (Hud.Session!=null && (now-noSnapshotSince).TotalSeconds<3) return;
        if (!busy && now>=nextQuery) Query();
        Current=Reading.Official(quota,now);
    }
    async void Query() {
        busy=true;
        if (rpc==null) rpc=new Rpc();
        var client=rpc;
        try {
            quota=await client.ReadQuota(quota);
            failures=0; nextQuery=DateTimeOffset.UtcNow.AddSeconds(45);
        } catch {
            quota.MarkFetchFailed(); quota.Error="读取失败";
            nextQuery=DateTimeOffset.UtcNow.AddSeconds(QuotaNetwork.RetrySeconds(++failures));
            Release();
        } finally {
            busy=false;
            if (closed || Current.FromHud) Release();
        }
    }
    void Release() {
        Rpc old=rpc; rpc=null;
        if (old!=null) Task.Run(()=>old.Dispose());
    }
    public void Dispose() {
        closed=true;
        if (rpc!=null) { rpc.Dispose(); rpc=null; }
    }
}
}
