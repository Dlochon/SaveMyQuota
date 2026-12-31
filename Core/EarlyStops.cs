namespace Reserve;

// One optional early request per selected turn. This never changes Gate or
// creates permission to continue. All ordinary thresholds remain in force.
public sealed class EarlyStops
{
    sealed record Rule(string Account,Settings Policy,Window Original,int Line,bool Taper,DateTimeOffset Start)
    {
        public Window Last {get;set;}=Original;
        public int At(DateTimeOffset now)
        {
            int floor=Policy.Threshold(Original.Minutes);
            if(!Taper)return Line;
            double fraction=Math.Clamp((Original.Reset-now).TotalSeconds/(Original.Reset-Start).TotalSeconds,0,1);
            return floor+(int)Math.Ceiling((Line-floor)*fraction);
        }
    }
    readonly Dictionary<string,Rule> rules=new();
    public void Set(string key,Settings policy,Reading sample,int minutes,int line,bool taper,DateTimeOffset now)
    {
        var w=sample.Windows.SingleOrDefault(x=>x.Minutes==minutes);
        if(!policy.Valid||!policy.Enabled||w==null||w.Reset<=now||sample.Incomplete||!sample.Fresh(now)||
            sample.AccountStamp is not {Length:64} account||policy.Threshold(minutes)<=0||
            line<=policy.Threshold(minutes)||line>100||sample.Trigger(policy,now)!=null)throw new InvalidOperationException();
        lock(rules)
        {
            if(rules.Count>=100&&!rules.ContainsKey(key))throw new InvalidOperationException();
            rules[key]=new(account,policy,w,line,taper,now);
        }
    }
    public void Clear(){lock(rules)rules.Clear();}
    public void Remove(string key){lock(rules)rules.Remove(key);}
    public string Label(string key,DateTimeOffset now)
    {
        lock(rules)return rules.TryGetValue(key,out var rule)&&now<rule.Original.Reset?
            (rule.Original.Minutes==300?"5h ":Ui.T("周 "))+rule.At(now)+"%"+(rule.Taper?" ↓":""):"";
    }
    static bool Changed(Rule rule,Reading q,DateTimeOffset now)
    {
        var old=rule.Last;
        var current=q.Windows.FirstOrDefault(x=>x.Minutes==old.Minutes);
        return now>=rule.Original.Reset||now>=old.Reset||q.AccountStamp!=rule.Account||current==null||current.Reset<=now||
            old.Remaining<100 && (current.Remaining==100||current.Reset>old.Reset&&current.Remaining>old.Remaining);
    }
    public void Observe(Reading? q,DateTimeOffset now)
    {
        if(q==null||!q.Fresh(now))return;
        lock(rules)
            foreach(var (key,rule) in rules.ToArray())
            {
                if(q.Sampled<rule.Start)continue;
                if(Changed(rule,q,now))rules.Remove(key);
                else rule.Last=q.Windows.Single(w=>w.Minutes==rule.Original.Minutes);
            }
    }
    public bool Take(string key,string scope,Settings policy,Reading? q,DateTimeOffset now)
    {
        lock(rules)
        {
            if(!rules.TryGetValue(key,out var rule)||rule.Policy!=policy||q==null||q.Sampled<rule.Start||
                !q.Fresh(now)||q.Incomplete||policy.Target!=null&&policy.Target!=scope)return false;
            if(Changed(rule,q,now)||q.Trigger(policy,now)!=null){rules.Remove(key);return false;}
            var current=q.Windows.Single(x=>x.Minutes==rule.Original.Minutes);
            return current.Remaining<=rule.At(now)&&rules.Remove(key);
        }
    }
}
