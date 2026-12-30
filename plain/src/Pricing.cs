using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CodexUsageBar {
// USD per million. Source and date in README. Rates apply per response, never to a daily sum.
static class Pricing {
    sealed class Card {
        internal readonly decimal In,Read,Out,Fast;
        internal readonly bool Long,Write;
        internal Card(decimal input,decimal read,decimal output,decimal fast=2m,bool extended=true,bool write=true) {
            In=input;Read=read;Out=output;Fast=fast;Long=extended;Write=write;
        }
    }
    static readonly Dictionary<string,Card> Cards=new Dictionary<string,Card>(StringComparer.OrdinalIgnoreCase) {
        {"gpt-6.3-astra",new Card(8,.4m,40)},{"gpt-6.2-astra",new Card(8,.4m,40)},
        {"gpt-6.2-sol",new Card(2,.1m,10)},{"gpt-6.1-sol",new Card(2,.1m,10)},
        {"gpt-6.1-terra",new Card(1,.05m,5)},{"gpt-6-astra",new Card(10,1,50)},
        {"gpt-6-sol",new Card(2,.2m,10)},{"gpt-6-luna",new Card(.1m,.01m,.5m)},
        {"gpt-5.6-sol",new Card(5,.5m,30)},{"gpt-5.6-terra",new Card(2,.2m,12)},
        {"gpt-5.6-luna",new Card(.2m,.02m,1.2m)},
        {"gpt-5.5",new Card(5,.5m,30,2.5m,true,false)},{"gpt-5.4",new Card(2.5m,.25m,15,2,true,false)},
        {"gpt-5.4-mini",new Card(.75m,.075m,4.5m,2,false,false)},
        {"gpt-5.4-nano",new Card(.2m,.02m,1.25m,0,false,false)},
        {"gpt-5.3-codex",new Card(1.75m,.175m,14,0,false,false)},
        {"gpt-5.2-codex",new Card(1.75m,.175m,14,0,false,false)},
        {"gpt-5.1-codex-max",new Card(1.25m,.125m,10,0,false,false)},
        {"gpt-5.1-codex",new Card(1.25m,.125m,10,0,false,false)},
        {"gpt-5.1-codex-mini",new Card(.25m,.025m,2,0,false,false)},
        {"gpt-5-codex",new Card(1.25m,.125m,10,0,false,false)},
        {"gpt-5.2",new Card(1.75m,.175m,14,2,false,false)},{"gpt-5.1",new Card(1.25m,.125m,10,2,false,false)}
    };
    internal static string Mode(string raw) {
        switch ((raw??"").ToLowerInvariant()) {
            case "default":case "standard":return "standard";
            case "priority":case "fast":return "fast";
            case "auto":case "":return "";
            default:return raw.ToLowerInvariant();
        }
    }
    internal static string Base(string model) {
        return Regex.Replace(model??"",@"-\d{4}-\d\d-\d\d$","").ToLowerInvariant();
    }
    internal static decimal? Cost(string model,string tier,DateTimeOffset time,Counts usage) {
        Card c;
        if (!Cards.TryGetValue(model,out c)) {
            model=Base(model);
            if(!Cards.TryGetValue(model,out c))return null;
        }
        if (!usage.ReadKnown || (usage.Write>0 && !c.Write)) return null;
        bool extended=c.Long && usage.Input>272000;
        decimal speed=1;
        switch(Mode(tier)) {
            case "standard": case "":break;
            case "fast":
                if (c.Fast==0 || (extended && !c.Write)) return null;
                speed=c.Fast;break;
            case "ultrafast":
                if (model=="gpt-6-astra")speed=6;
                else if (model=="gpt-6.2-astra" || model=="gpt-6.2-sol")
                    speed=time.UtcDateTime<new DateTime(2027,3,1,8,0,0,DateTimeKind.Utc)?3:6;
                else return null;
                break;
            default:return null;
        }
        decimal input=(usage.Input-usage.Read-usage.Write)*c.In+usage.Read*c.Read+usage.Write*c.In*1.25m;
        return (input*(extended?2m:1m)+usage.Output*c.Out*(extended?1.5m:1m))*speed/1000000m;
    }
}
}
