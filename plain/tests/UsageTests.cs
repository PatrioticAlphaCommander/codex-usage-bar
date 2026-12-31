using System;
using System.IO;
using System.Text;
using System.Linq;

namespace CodexUsageBar {
static class UsageTests {
    static readonly DateTimeOffset Now=new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-3).AddHours(12));
    static readonly Encoding Utf8=new UTF8Encoding(false);
    static int passed;
    static void Assert(bool ok,string name) {
        if(!ok)throw new InvalidDataException(name);
        passed++;
    }
    static string Row(string type,object payload,int seconds) {
        return Json.Encode(new{timestamp=Now.AddSeconds(seconds).ToString("o"),type=type,payload=payload})+"\n";
    }
    static string Session(string id,bool child=false,string provider="openai",object parent=null) {
        return Row("session_meta",new{id=id,originator="Codex Desktop",thread_source=child?"subagent":"user",
            model_provider=provider,source="vscode",history_base=parent},-100000);
    }
    static string Start(string id,int second) {
        return Row("event_msg",new{type="task_started",turn_id=id},second)+
            Row("turn_context",new{turn_id=id,model="gpt-6.3-astra"},second);
    }
    static object Tokens(long i,long o,long r=0,long w=0,long reasoning=0) {
        return Json.Parse(Json.Encode(new{input_tokens=i,output_tokens=o,cached_input_tokens=r,cache_write_input_tokens=w,reasoning_output_tokens=reasoning,total_tokens=i+o}));
    }
    static string Response(string id,int second,object tokens,string thread="main",string model="gpt-6.3-astra",string tier="standard",string turn="a") {
        return Row("token_usage_record",new{thread_id=thread,turn_id=turn,response_id=id,model=model,service_tier=tier,usage=tokens},second);
    }
    static string Snapshot(int seconds,long input,long output,long read=0) {
        return Row("event_msg",new{type="token_count",info=new{total_token_usage=Tokens(input,output,read)}},seconds);
    }
    static UsageSnapshot Scan(LocalUsage ledger) {return ledger.Scan(Now,TimeZoneInfo.Utc,true);}
    static void Prices() {
        Counts c=Counts.Parse(Tokens(1000,50,600,100,20));
        Assert(Pricing.Cost("gpt-6.3-astra","standard",Now,c)==.00564m,"ordinary + read + write + output");
        Assert(Pricing.Cost("gpt-6.3-astra","priority",Now,c)==.01128m,"priority");
        Assert(Pricing.Cost("gpt-6.3-astra","",Now,Counts.Parse(Tokens(272000,100)))==2.18m,"threshold");
        Assert(Pricing.Cost("gpt-6.3-astra","",Now,Counts.Parse(Tokens(272001,100)))==4.358016m,"long context");
        Assert(Pricing.Cost("gpt-5.4-2026-03-05","standard",Now,Counts.Parse(Tokens(1000,100)))==.004m,"model snapshot");
        Assert(Pricing.Cost("unknown","standard",Now,c)==null && Pricing.Cost("gpt-6.3-astra","other",Now,c)==null,"no invented price");
    }
    static void Modern(string root) {
        var ledger=new LocalUsage(root);
        Assert(Scan(ledger).Missing,"absent log directory");
        string sessions=Path.Combine(root,"sessions"),archive=Path.Combine(root,"archived_sessions");
        Directory.CreateDirectory(sessions);Directory.CreateDirectory(archive);
        string file=Path.Combine(sessions,"main.jsonl");
        string large=Row("response_item",new{text=new string('x',1080000)+"token_usage_record"},-11);
        string baseline=Session("main")+Start("a",-10)+large+Response("r1",-8,Tokens(1000,50,600,100,20))+Snapshot(-8,1000,50,600);
        File.WriteAllText(file,baseline,Utf8);
        var s=Scan(ledger);
        Assert(s.Calls==1 && s.Today.Total==1050 && s.Cost==.00564m && !s.Partial,"no duplicate snapshot");
        Assert(s.Turn.Input==1000 && s.Turn.Output==50 && s.Elapsed(Now)==10 && s.Steps==1,"turn");
        var r=new Reading();r.Apply(s,Now);
        Assert(r.InRate.Value=="100" && r.OutRate.Value=="5" && !r.Previous,"current rates");
        Assert(r.Input.Meta=="普通 300" && r.Cache.Meta=="命中率 60.00%" && r.Output.Meta=="推理 20","component accounting");
        string waiting=Path.Combine(sessions,"waiting.jsonl");
        File.WriteAllText(waiting,Session("waiting")+Start("blank",-1),Utf8);
        Assert(Scan(ledger).Turn.Total==1050,"pending turn cannot mask active rate");
        File.AppendAllText(waiting,Response("latest",0,Tokens(111,20),"waiting","gpt-6.3-astra","standard","blank"),Utf8);
        Assert(Scan(ledger).Turn.Total==131,"prefer newest active turn with evidence");
        File.Delete(waiting);
        Assert(Scan(ledger).Turn.Total==1050,"resume previous active turn");
        long read=ledger.BytesRead;
        Scan(ledger); Assert(ledger.BytesRead==read,"unchanged files");
        var next=Response("r2",-6,Tokens(250,10));
        File.AppendAllText(file,next.Substring(0,37),Utf8);
        Assert(Scan(ledger).Today.Total==1050,"ignore partial last line");
        File.AppendAllText(file,next.Substring(37),Utf8);
        s=Scan(ledger);Assert(s.Today.Total==1310 && s.Steps==2,"append");
        File.Copy(file,Path.Combine(archive,"copy.jsonl"));
        Assert(Scan(ledger).Today.Total==1310,"archived duplicate");
        File.WriteAllText(Path.Combine(sessions,"child.jsonl"),Session("kid",true)+Start("b",-5)+
            Response("r3",-4,Tokens(100,10),"kid","future-model","standard","b"),Utf8);
        File.WriteAllText(Path.Combine(sessions,"other.jsonl"),Session("other",false,"external")+
            Response("non",-4,Tokens(100,10),"other"),Utf8);
        s=Scan(ledger);
        Assert(s.Calls==3 && s.Today.Total==1420 && s.Unpriced==1 && s.Turn.Total==1310,"scope");
        r.Apply(s,Now);
        Assert(r.Price.Value.StartsWith("≥") && r.LocalNote.Contains("未计价"),"partial pricing");
        File.AppendAllText(file,Row("event_msg",new{type="task_complete",turn_id="a",duration_ms=5000},-5),Utf8);
        s=Scan(ledger);
        Assert(s.Closed && s.Elapsed(Now)==5,"completed duration");
        r.Apply(s,Now);Assert(r.Previous && r.InRate.Value=="250" && r.OutRate.Value=="12","previous rates");
        File.AppendAllText(file,Response("r1",-8,Tokens(1001,50,600,100,20)),Utf8);
        s=Scan(ledger);Assert(s.Partial && s.Today.Total==370 && s.TurnBad,"conflicting duplicate excluded");
        File.WriteAllText(file,Session("main")+Response("r4",-2,Tokens(1,2)),Utf8);
        s=Scan(ledger);Assert(!s.Partial && s.Today.Total==1423,"file truncation");
        Assert(ledger.Scan(Now.AddDays(1),TimeZoneInfo.Utc,true).Today.Total==0,"local day rollover");
    }
    static void Overnight(string root) {
        string dir=Path.Combine(root,"sessions");Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"long.jsonl");
        var log=new LogFile(file,Now.AddHours(-12),null);
        var text=new StringBuilder(Session("main"));
        for(int i=0;i<300;i++) {
            string turn="old-"+i;
            text.Append(Start(turn,-50000+i)).Append(Response("r"+i,-50000+i,Tokens(100,10),turn:turn));
        }
        text.Append(Start("night",-43230)).Append(Response("night1",-43210,Tokens(100,10),turn:"night"))
            .Append(Response("night2",-43190,Tokens(200,20),turn:"night"));
        File.WriteAllText(file,text.ToString(),Utf8);
        foreach(string line in File.ReadLines(file))log.Accept(line);
        Assert(log.Rows.Count==2 && log.Turns.Count==301,"bounded history keeps only the overnight turn");
        var ledger=new LocalUsage(root);
        var s=Scan(ledger);
        Assert(s.Today.Total==220 && s.Turn.Total==330 && s.Steps==2,"midnight splits billing, not the turn");
        string next=Start("next",-15)+Response("new",-12,Tokens(50,5),turn:"next");
        File.AppendAllText(file,next,Utf8);
        foreach(string line in next.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries))log.Accept(line);
        Assert(log.Rows.Count==2 && log.Rows.All(r=>r.At>=log.Cutoff),"release overnight history on next start");
        s=Scan(ledger);
        Assert(s.Today.Total==275 && s.Turn.Total==55 && s.Steps==1 && !s.Partial,"same-day charges survive turn change");
    }
    static void Legacy(string root) {
        string sessions=Path.Combine(root,"sessions");Directory.CreateDirectory(sessions);
        var ledger=new LocalUsage(root);
        string file=Path.Combine(sessions,"page.jsonl");
        var id=Guid.NewGuid().ToString("D");
        string header=Session(id)+Snapshot(-50000,1000000,5000,1000);
        string file0=Path.Combine(sessions,"rollout-"+id+".jsonl");
        File.WriteAllText(file0,header+Snapshot(-49000,2000000,8000,2000),Utf8);
        var parent=new{thread_id=id,end_byte_offset=Utf8.GetByteCount(header)};
        File.WriteAllText(file,Session("page",false,"openai",parent)+Start("b",-15)+Snapshot(-12,1000100,5030,1020)+Snapshot(-8,1000100,5030,1020),Utf8);
        var s=Scan(ledger);
        Assert(s.Today.Total==130 && s.Turn.Input==100 && s.Today.Read==20 && !s.Partial,"inherited baseline");
        File.AppendAllText(file,Snapshot(-5,40,20,10),Utf8);
        s=Scan(ledger);
        Assert(s.Today.Total==190 && s.Today.Read==30 && s.Unpriced==0,"counter reset");
        File.Delete(file0);s=Scan(new LocalUsage(root));
        Assert(s.Partial && s.Today.Total<1000,"missing parent");
    }
    internal static void Run() {
        string root=Path.Combine(Program.Root,"samples-"+Guid.NewGuid().ToString("N"));
        try {
            Prices(); Modern(Path.Combine(root,"new")); Legacy(Path.Combine(root,"old")); Overnight(Path.Combine(root,"night"));
            Console.WriteLine("PASS: {0} independent usage checks",passed);
        } finally {
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }
}
}
