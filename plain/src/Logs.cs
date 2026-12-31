using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexUsageBar {
sealed class Counts {
    internal long Input,Output,Read,Write,Reason;
    internal bool ReadKnown=true,ReasonKnown=true;
    internal long Total { get { return Input+Output; } }
    static long Number(object u,string key,bool optional=false) {
        object n=Json.Get(u,key);
        if(n==null && optional)return 0;
        if(!(n is int || n is long) || Json.Num(n)<0)throw new InvalidDataException();
        return Json.Num(n);
    }
    internal static Counts Parse(object u) {
        var c=new Counts {Input=Number(u,"input_tokens"),Output=Number(u,"output_tokens"),
            Read=Number(u,"cached_input_tokens",true),Write=Number(u,"cache_write_input_tokens",true),
            Reason=Number(u,"reasoning_output_tokens",true),ReadKnown=Json.Get(u,"cached_input_tokens")!=null,
            ReasonKnown=Json.Get(u,"reasoning_output_tokens")!=null};
        if(c.Read>c.Input || c.Write>c.Input-c.Read || c.Reason>c.Output || c.Input>long.MaxValue-c.Output ||
           (Json.Get(u,"total_tokens")!=null && Number(u,"total_tokens")!=c.Total)) throw new InvalidDataException();
        return c;
    }
    internal void Add(Counts c) {
        checked {Input+=c.Input;Output+=c.Output;Read+=c.Read;Write+=c.Write;Reason+=c.Reason;}
        ReadKnown&=c.ReadKnown;ReasonKnown&=c.ReasonKnown;
    }
    internal Counts Delta(Counts old) {
        if(Input<old.Input || Output<old.Output)return this;
        var d=new Counts{Input=Input-old.Input,Output=Output-old.Output,Read=Read-old.Read,
            Write=Write-old.Write,Reason=Reason-old.Reason,ReadKnown=ReadKnown&&old.ReadKnown,ReasonKnown=ReasonKnown&&old.ReasonKnown};
        if(d.Read<0 || d.Write<0 || d.Read>d.Input || d.Write>d.Input-d.Read || d.Reason<0 || d.Reason>d.Output)
            throw new InvalidDataException();
        return d;
    }
    internal bool Same(Counts c) {
        return Input==c.Input && Output==c.Output && Read==c.Read && Write==c.Write && Reason==c.Reason &&
            ReadKnown==c.ReadKnown && ReasonKnown==c.ReasonKnown;
    }
}

sealed class Charge {
    internal string Id,Thread,Turn,Model,Tier,Provider;
    internal DateTimeOffset At;
    internal Counts Tokens;
    internal bool Same(Charge c) {
        return Thread==c.Thread && Turn==c.Turn && At==c.At && Model==c.Model && Tier==c.Tier &&
            Provider==c.Provider && Tokens.Same(c.Tokens);
    }
}

// Binary framing avoids allocating a string for each tool result or image. Commit
// the offset only at LF, so an incomplete last line is read again on the next scan.
sealed class LogLines {
    [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr memchr(IntPtr start,int value,UIntPtr bytes);
    readonly byte[] block=new byte[512*1024];
    const int Limit=8*1024*1024;
    static bool Wanted(byte[] buffer,int start,int length,bool modern) {
        var prefix=Encoding.UTF8.GetString(buffer,start,Math.Min(length,320));
        if(prefix.IndexOf("\"token_usage_record\"",StringComparison.Ordinal)>=0 ||
           prefix.IndexOf("\"session_meta\"",StringComparison.Ordinal)>=0 ||
           prefix.IndexOf("\"turn_context\"",StringComparison.Ordinal)>=0)return true;
        return prefix.IndexOf("\"event_msg\"",StringComparison.Ordinal)>=0 &&
            ((!modern && prefix.IndexOf("\"token_count\"",StringComparison.Ordinal)>=0) ||
            prefix.IndexOf("\"task_started\"",StringComparison.Ordinal)>=0 ||
            prefix.IndexOf("\"task_complete\"",StringComparison.Ordinal)>=0 ||
            prefix.IndexOf("\"turn_aborted\"",StringComparison.Ordinal)>=0);
    }
    internal long Read(Stream stream,long offset,long end,LogFile log) {
        stream.Position=offset;
        var pin=GCHandle.Alloc(block,GCHandleType.Pinned);
        try {
            IntPtr basePtr=pin.AddrOfPinnedObject();
            using(var carry=new MemoryStream()) {
                bool ignored=false;
                while(stream.Position<end) {
                    long origin=stream.Position;
                    int n=stream.Read(block,0,(int)Math.Min(end-origin,block.Length));
                    if(n==0)throw new EndOfStreamException();
                    int pos=0;
                    while(pos<n) {
                        IntPtr lf=memchr(IntPtr.Add(basePtr,pos),10,new UIntPtr((uint)(n-pos)));
                        int stop=lf==IntPtr.Zero?n:(int)(lf.ToInt64()-basePtr.ToInt64());
                        int len=stop-pos;
                        if(!ignored && carry.Length==0 && (len>=320 || stop<n))
                            ignored=!Wanted(block,pos,len,log.Modern);
                        if(!ignored) {
                            if(carry.Length+len>Limit) {log.Bad=true;ignored=true;}
                            else if(carry.Length==0 && stop<n) log.Accept(Encoding.UTF8.GetString(block,pos,len));
                            else {
                                carry.Write(block,pos,len);
                                if(carry.Length>=320 || stop<n) {
                                    ignored=!Wanted(carry.GetBuffer(),0,(int)carry.Length,log.Modern);
                                    if(!ignored && stop<n) log.Accept(Encoding.UTF8.GetString(carry.GetBuffer(),0,(int)carry.Length));
                                }
                            }
                        }
                        if(stop<n){offset=origin+stop+1;carry.SetLength(0);ignored=false;}
                        pos=stop+1;
                    }
                }
            }
            return offset;
        } finally {pin.Free();}
    }
}

sealed class LogFile {
    internal string Thread="",Provider="",Turn="",Model="",Tier="";
    internal readonly string Path;
    internal bool Modern,Bad,Desktop,Child,Closed,Inherited,ReadError,HasResponse;
    internal long Offset,Stamp,Length;
    internal DateTimeOffset Created,Started,Ended,Last;
    internal long DurationMs;
    internal readonly List<Charge> Rows=new List<Charge>();
    internal readonly Dictionary<string,string> Models=new Dictionary<string,string>();
    internal readonly Dictionary<string,string> Tiers=new Dictionary<string,string>();
    internal readonly HashSet<string> Turns=new HashSet<string>();
    internal readonly DateTimeOffset Cutoff;
    internal readonly Func<object,string,Counts> Parent;
    internal Counts Counter=new Counts();
    object history;
    bool baselineUnknown,hasPriorDay;
    internal LogFile(string path,DateTimeOffset cutoff,Func<object,string,Counts> parent) {
        Path=path;Cutoff=cutoff;Parent=parent;
    }
    static string Text(object row,string key) {return Json.Get(row,key) as string??"";}
    static string First(string a,string b) {return a.Length==0?b:a;}
    internal Counts Baseline(){return history==null?Counter:Parent(history,Path);}
    static string Setting(Dictionary<string,string> map,string turn) {
        string value;return map.TryGetValue(turn,out value)?value:"";
    }
    internal void Accept(string line) {
        try { Apply(line); }
        catch(Exception e) {
            if(!(e is FormatException || e is ArgumentException || e is InvalidDataException || e is InvalidOperationException ||
                e is OverflowException || e is IOException || e is UnauthorizedAccessException))throw;
            Bad=true;
        }
    }
    void Apply(string line) {
        object row=Json.Parse(line.TrimStart('\ufeff')),p=Json.Get(row,"payload");
        string kind=Text(row,"type");
        if(kind!="token_usage_record" && kind!="session_meta" && kind!="turn_context" && kind!="event_msg")return;
        DateTimeOffset at;
        if(!DateTimeOffset.TryParse(Text(row,"timestamp"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out at))
            throw new InvalidDataException();
        string turn=Text(p,"turn_id");
        if(kind=="session_meta") {
            Thread=Text(p,"id");Provider=Text(p,"model_provider");Created=at;
            Child=Text(p,"thread_source")=="subagent" || Json.Get(Json.Get(p,"source"),"subagent")!=null;
            string origin=Text(p,"originator");
            Desktop=!Child && (origin.Equals("Codex Desktop",StringComparison.OrdinalIgnoreCase) ||
                origin.Equals("codex_work_desktop",StringComparison.OrdinalIgnoreCase) || Text(p,"source")=="vscode");
            history=Json.Get(p,"history_base");
            Inherited=history!=null || Json.Get(p,"forked_from_id")!=null;
            return;
        }
        if(kind=="turn_context") {
            string model=Text(p,"model"),tier=Pricing.Mode(Text(p,"service_tier"));
            if(Turn=="" && turn!="" && at>=Created) {
                Turn=turn;Started=Last=at;Turns.Add(turn);
            }
            if(turn.Length>0) {
                if(model!="")Models[turn]=model;
                if(tier!="")Tiers[turn]=tier;
            }
            if(turn==Turn || Turn=="") {Model=model;Tier=tier;}
            return;
        }
        string type=Text(p,"type");
        if(kind=="event_msg" && type=="task_started" && at>=Created && turn!="" && Turns.Add(turn) && at>=Started) {
            // Only the latest turn needs its pre-midnight responses for rates.
            // Keep today's rows for billing, even when timestamps arrive out of order.
            if(hasPriorDay) {
                Rows.RemoveAll(r=>r.At<Cutoff);
                if(Rows.Capacity>4096 && Rows.Count<Rows.Capacity/4)Rows.TrimExcess();
                hasPriorDay=false;
            }
            Started=Last=at;Turn=turn;Ended=default(DateTimeOffset);DurationMs=0;Closed=false;HasResponse=false;
            Model=Setting(Models,turn); Tier=Setting(Tiers,turn);return;
        }
        if(kind=="event_msg" && (type=="task_complete" || type=="turn_aborted") && at>=Started &&
            (turn==Turn || turn=="") && Turn!="") {
            Closed=true;Ended=Last=at;DurationMs=Json.Num(Json.Get(p,"duration_ms"));return;
        }
        string id,thread=Thread,modelName="",tierName="",provider="";
        Counts tokens;
        if(kind=="token_usage_record") {
            if(!Modern){Modern=true;Rows.Clear();hasPriorDay=false;}
            id=Text(p,"response_id");
            if(id=="")throw new InvalidDataException();
            id="r/"+id;thread=First(Text(p,"thread_id"),Thread);
            turn=First(turn,Turn);provider=Text(p,"model_provider");modelName=Text(p,"model");tierName=Text(p,"service_tier");
            if (at<Cutoff && (turn!=Turn || at<Started || Started==default(DateTimeOffset)))return;
            tokens=Counts.Parse(Json.Get(p,"usage"));
        } else if(type=="token_count" && !Modern) {
            var usage=Json.Get(Json.Get(p,"info"),"total_token_usage");
            if(usage==null)return;
            if(history!=null) {
                object reference=history; history=null;
                try {Counter=Parent(reference,Path);}
                catch(Exception) {baselineUnknown=true;Bad=true;}
            }
            Counts current;
            try {current=Counts.Parse(usage);}catch {baselineUnknown=true;throw;}
            var previous=Counter; Counter=current;
            if(baselineUnknown) {baselineUnknown=false;return;}
            tokens=current.Delta(previous);
            if(tokens.Total==0)return;
            turn=First(turn,Turn);
            id="s/"+at.UtcTicks+"/"+current.Input+"/"+current.Output+"/"+current.Read;
        } else return;
        if(at>=Started && turn==Turn && thread==Thread){Last=at;HasResponse=true;}
        if(at<Cutoff && (at<Started || turn!=Turn || Started==default(DateTimeOffset)))return;
        if(at<Cutoff)hasPriorDay=true;
        string m=First(modelName,Setting(Models,turn)),t=First(tierName,Setting(Tiers,turn));
        if(turn==Turn && thread==Thread) {m=Model=First(m,Model);t=Tier=First(t,Tier);}
        Rows.Add(new Charge {Id=id,At=at,Thread=thread,Turn=turn,Provider=First(provider,thread==Thread?Provider:""),
            Model=m,Tier=Pricing.Mode(t),Tokens=tokens});
    }
}
}
