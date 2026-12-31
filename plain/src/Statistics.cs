using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CodexUsageBar {
sealed class UsageSnapshot {
    internal readonly Counts Today=new Counts(),Turn=new Counts();
    internal int Calls,Unpriced,Assumed,Turns,Steps;
    internal string Model="",Tier="",Day="",Zone="";
    internal bool Partial,Missing,Failed,HasTurn,Closed,Inherited,TurnBad;
    internal DateTimeOffset Started,End,Last;
    internal decimal Cost;
    internal double Elapsed(DateTimeOffset now) {
        return Math.Max(0,((Closed?End:now)-Started).TotalSeconds);
    }
}

// All state is local to this process. The UI only receives completed snapshots.
sealed class LocalUsage {
    readonly string home;
    readonly Dictionary<string,LogFile> files=new Dictionary<string,LogFile>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> settings=new Dictionary<string,string>(StringComparer.Ordinal);
    readonly HashSet<string> parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly LogLines lines=new LogLines();
    // Only the scan worker owns these buffers. Reuse their storage across appends,
    // without pinning deleted or replaced files through the previous merge.
    Dictionary<string,Charge> unique=new Dictionary<string,Charge>(StringComparer.Ordinal);
    readonly HashSet<string> conflicts=new HashSet<string>(StringComparer.Ordinal);
    long feedbackCursor;
    DateTimeOffset cutoff,discoverAt,tiersAt;
    TimeZoneInfo zone;
    string day;
    bool discoveryError,missing,compressed;
    internal long BytesRead;
    UsageSnapshot last;
    bool changed;
    DateTimeOffset refreshAt;
    internal LocalUsage(string root) {home=root;}
    static DateTimeOffset Midnight(DateTimeOffset now,TimeZoneInfo zone) {
        DateTime local=DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(now,zone).Date,DateTimeKind.Unspecified);
        while(zone.IsInvalidTime(local)) local=local.AddMinutes(1);
        var offset=zone.IsAmbiguousTime(local)?zone.GetAmbiguousTimeOffsets(local).Max():zone.GetUtcOffset(local);
        return new DateTimeOffset(local,offset).ToUniversalTime();
    }
    IEnumerable<string> Roots() {
        foreach(var name in new[]{"sessions","archived_sessions"}) {
            string path=Path.Combine(home,name);
            if(Directory.Exists(path))yield return path;
        }
    }
    Counts Parent(object reference,string child) {
        Guid id; long limit=Json.Num(Json.Get(reference,"end_byte_offset"));
        if(!Guid.TryParseExact(Json.Str(Json.Get(reference,"thread_id")),"D",out id) || limit<=0 ||
            parents.Count>=16 || !parents.Add(id.ToString())) throw new InvalidDataException();
        try {
            foreach(string root in Roots()) foreach(string path in Directory.EnumerateFiles(root,"*"+id+".jsonl",SearchOption.AllDirectories)) {
                if(String.Equals(child,path,StringComparison.OrdinalIgnoreCase))continue;
                var source=new LogFile(path,cutoff,Parent);
                using(var stream=Open(path)) {
                    if(limit>stream.Length || new LogLines().Read(stream,0,limit,source)!=limit || source.Bad ||
                        source.Modern || source.Thread.Length==0)throw new InvalidDataException();
                }
                return source.Baseline();
            }
            throw new InvalidDataException();
        } finally {parents.Remove(id.ToString());}
    }
    static FileStream Open(string path) {
        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
    }
    void Discover(DateTimeOffset now) {
        discoveryError=false;missing=true;compressed=false;
        discoverAt=now.AddSeconds(5);
        foreach(var folder in Roots()) {
            missing=false;
            try {
                foreach(var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl*",SearchOption.AllDirectories)) {
                    if(file.LastWriteTimeUtc<cutoff.UtcDateTime)continue;
                    if(file.Name.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase)) {compressed=true;continue;}
                    if(!file.Name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase))continue;
                    if(!files.ContainsKey(file.FullName))files.Add(file.FullName,new LogFile(file.FullName,cutoff,Parent));
                }
            } catch(IOException){discoveryError=true;}catch(UnauthorizedAccessException){discoveryError=true;}
        }
    }
    void Tail(string path) {
        var log=files[path];
        try {
            var info=new FileInfo(path);
            if(!info.Exists){files.Remove(path);discoverAt=default(DateTimeOffset);changed=true;return;}
            long stamp=info.LastWriteTimeUtc.Ticks, length=info.Length;
            if(log.Length==length && log.Stamp==stamp && !log.ReadError)return;
            changed=true;
            if(length<log.Length || (length==log.Length && stamp!=log.Stamp) || log.ReadError)
                files[path]=log=new LogFile(path,cutoff,Parent);
            using(var f=Open(path)) {
                BytesRead+=length-log.Offset;
                log.Offset=lines.Read(f,log.Offset,length,log);
                log.Length=length;log.Stamp=stamp;log.ReadError=false;
            }
        } catch(IOException){log.ReadError=changed=true;}catch(UnauthorizedAccessException){log.ReadError=changed=true;}
    }
    void Tiers(DateTimeOffset now) {
        if(now<tiersAt)return;
        tiersAt=now.AddSeconds(15);
        try {
            feedbackCursor=TierLog.Feedback(Path.Combine(home,"logs_2.sqlite"),feedbackCursor,delegate(string thread,string turn,string model,string tier) {
                string key=thread+"/"+turn+"/"+model,old;
                changed=true;
                settings[key]=settings.TryGetValue(key,out old)&&old!=tier?"?":tier;
            });
        } catch(Exception e) {
            if(!(e is IOException || e is UnauthorizedAccessException || e is DllNotFoundException || e is EntryPointNotFoundException ||
                e is BadImageFormatException))throw;
        }
    }
    internal UsageSnapshot Scan(DateTimeOffset now,TimeZoneInfo local,bool discover=false) {
        string today=TimeZoneInfo.ConvertTime(now,local).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        if(day!=today || zone==null || !zone.Equals(local)) {
            day=today;zone=local;cutoff=Midnight(now,zone);
            files.Clear();settings.Clear();feedbackCursor=0;
            unique=new Dictionary<string,Charge>(StringComparer.Ordinal);
            conflicts.Clear();conflicts.TrimExcess();
            discoverAt=tiersAt=default(DateTimeOffset);
        }
        if(discover || now>=discoverAt) {Discover(now);changed=true;}
        foreach(string path in files.Keys.ToArray())Tail(path);
        Tiers(now);
        if(last==null || changed || now>=refreshAt) {
            refreshAt=DateTimeOffset.MaxValue;
            try {last=Merge(now);changed=false;}
            finally {unique.Clear();conflicts.Clear();}
        }
        return last;
    }
    static bool OpenAI(string provider) {return String.Equals(provider,"openai",StringComparison.OrdinalIgnoreCase);}
    string ResolveTier(string thread,string turn,string model,string given) {
        string normalized=Pricing.Mode(given),tier;
        if(normalized.Length==0 && settings.TryGetValue(thread+"/"+turn+"/"+model,out tier))normalized=tier;
        return normalized;
    }
    UsageSnapshot Merge(DateTimeOffset now) {
        var result=new UsageSnapshot{Day=day,Zone=zone.Id,Partial=discoveryError||compressed,Missing=missing};
        var providers=new Dictionary<string,string>(StringComparer.Ordinal);
        LogFile focus=null;
        var turns=new Dictionary<string,LogFile>(StringComparer.Ordinal);
        foreach(LogFile log in files.Values) {
            if(log.Thread!="" && log.Provider!="")providers[log.Thread]=log.Provider;
            result.Partial|=log.Bad || log.ReadError;
            if(log.Desktop && log.Turn!="" && log.Started<=now && (OpenAI(log.Provider)||log.Provider=="")) {
                LogFile old;
                if(!turns.TryGetValue(log.Thread,out old) || log.Started>old.Started ||
                    (log.Started==old.Started && (log.Closed && !old.Closed ||
                    log.Closed==old.Closed && log.Last>old.Last)))turns[log.Thread]=log;
            }
            foreach(var row in log.Rows) {
                if(row.At>now){if(row.At<refreshAt)refreshAt=row.At;continue;}
                Charge old;
                if(!unique.TryGetValue(row.Id,out old))unique.Add(row.Id,row);
                else if(!old.Same(row))conflicts.Add(row.Id);
            }
        }
        // An archived, incomplete copy of a completed turn must never look active.
        focus=turns.Values.OrderByDescending(l=>l.Closed?1:now-l.Last>=TimeSpan.FromMinutes(15)?0:l.HasResponse?3:2)
             .ThenByDescending(l=>l.Started).ThenByDescending(l=>l.Last).FirstOrDefault();
        if(focus!=null) {
            result.HasTurn=true;result.Started=focus.Started;result.Closed=focus.Closed;result.Last=focus.Last;
            result.End=focus.Ended;
            if(focus.Closed && focus.DurationMs>0 && focus.DurationMs<TimeSpan.FromDays(30).TotalMilliseconds)
                result.End=focus.Started.AddMilliseconds(focus.DurationMs);
            result.TurnBad=focus.ReadError;result.Turns=focus.Turns.Count;result.Inherited=focus.Inherited;
            result.Model=focus.Model;result.Tier=ResolveTier(focus.Thread,focus.Turn,focus.Model,focus.Tier);
        }
        DateTimeOffset latest=DateTimeOffset.MinValue;
        foreach(Charge row in unique.Values) {
            bool active=focus!=null && row.Thread==focus.Thread && row.Turn==focus.Turn && row.At>=focus.Started;
            if(conflicts.Contains(row.Id)) {if(row.At>=cutoff)result.Partial=true;if(active)result.TurnBad=true;continue;}
            string provider=row.Provider;
            if(provider=="")providers.TryGetValue(row.Thread,out provider);
            if(!OpenAI(provider) && !(String.IsNullOrEmpty(provider) && row.Model.StartsWith("gpt-",StringComparison.OrdinalIgnoreCase)))continue;
            if(active) {result.Turn.Add(row.Tokens);result.Steps++;}
            if(row.At<cutoff)continue;
            result.Today.Add(row.Tokens);result.Calls++;
            var tier=ResolveTier(row.Thread,row.Turn,row.Model,row.Tier);
            if(tier=="")result.Assumed++;
            decimal? cost=Pricing.Cost(row.Model,tier,row.At,row.Tokens);
            if(cost.HasValue)result.Cost+=cost.Value;else result.Unpriced++;
            if(result.HasTurn || row.At<=latest)continue;
            latest=row.At;result.Model=row.Model;result.Tier=tier;
        }
        return result;
    }
}
}
