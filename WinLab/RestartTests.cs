using Reserve;
using System.Diagnostics;

internal static class RestartTests
{
    const string Scope="fixture";
    static readonly Settings Saved=new(true,15,5);
    static readonly string Account=new('A',64);
    static void Require(bool ok){if(!ok)throw new Exception("restart invariant");}
    static void Reject(Action action)
    {
        try{action();}
        catch(Exception e) when(e is InvalidDataException or IOException or System.Security.Cryptography.CryptographicException){return;}
        throw new Exception("accepted invalid permission");
    }
    static Reading Quota(DateTimeOffset at,int left)=>new Reading(at,
        [new(300,left,at.AddHours(4)),new(10080,80,at.AddDays(2))]){AccountStamp=Account,OrdinaryAllowed=true};
    static AutoHead Done(TurnRef id,long end)=>new(id,Phase.Completed,end,false,true){InputStamp=new string('B',64)};
    internal static void Child(string dir)
    {
        if(!Path.GetFileName(dir).StartsWith("smq-restart-test-")||!File.Exists(Path.Combine(dir,"fixture-only")))
            throw new InvalidOperationException();
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var id=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
        var plan=new AutoContinue(id,Saved with{Target=TurnRef.Fingerprint(id.Thread)},Quota(now,60),false,true,now);
        Require(plan.Checkpoint()==null);
        var low=Quota(now,12);
        plan.Written(id,low,now);
        Require(plan.Checkpoint()==null);
        plan.Step(Done(id,now.ToUnixTimeSeconds()),low,now);
        new RestartStore(dir,Scope).Save(plan.Checkpoint()!,Saved);
    }

    internal static void Run()
    {
        var temp=Directory.CreateTempSubdirectory("smq-restart-test-");
        try
        {
            string dir=temp.FullName;
            File.WriteAllText(Path.Combine(dir,"fixture-only"),"");
            using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!){
                ArgumentList={"restart-child",dir},UseShellExecute=false,CreateNoWindow=true})!;
            Require(child.WaitForExit(15000)&&child.ExitCode==0);
            var path=Path.Combine(dir,Scope+".resume");
            var data=File.ReadAllBytes(path);
            Require(!System.Text.Encoding.UTF8.GetString(data).Contains(Account));
            var now=DateTimeOffset.UtcNow;
            var store=new RestartStore(dir,Scope);
            AutoContinue Load()=>store.Load(Saved,now)??throw new Exception("missing");
            Reject(()=>store.Load(Saved with{Week=7},now));
            Require(new RestartStore(dir,"other").Load(Saved,now)==null);
            var plan=Load();
            Require(plan.Repeat&&plan.Receipt&&plan.VerifiedTerminal==null);
            var low=Quota(now,12);
            var head=Done(plan.Current,now.ToUnixTimeSeconds());
            // Obtain the actual recorded end independently of wall clock boundary.
            var raw=System.Security.Cryptography.ProtectedData.Unprotect(data,
                System.Text.Encoding.UTF8.GetBytes("SaveMyQuota/stop/v1/"+Scope),
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            using var doc=System.Text.Json.JsonDocument.Parse(raw);
            head=head with{End=doc.RootElement.GetProperty("Stop").GetProperty("Head").GetProperty("End").GetInt64()};
            Require(plan.Step(head,low,now)==null&&!plan.Closed);
            foreach(var changed in new[]{head with{InputStamp="edited"},head with{State=Phase.Changed},
                head with{Id=new(plan.Current.Thread,Guid.NewGuid())},head with{Unfinished=false}})
            {
                var other=Load();
                Require(other.Step(changed,low,now)==null&&other.Closed);
            }
            var foreign=Load();
            foreign.Step(head,low with{AccountStamp=new string('C',64)},now);
            Require(foreign.Closed);
            var full=Quota(now,100);
            Require(plan.Step(head,full,now)==null);
            now=now.AddSeconds(5);
            plan=Load();
            Require(plan.Step(head,full with{Sampled=now},now)==null);
            now=now.AddSeconds(5);
            full=full with{Sampled=now};
            var message=plan.Step(head,full,now);
            Require(message!=null&&plan.BeginSubmit(message,full,now));
            var second=new RestartStore(dir,Scope);
            Require(second.Load(Saved,now)!=null);
            store.Consume();
            Reject(second.Consume);
            Require(!File.Exists(path)&&store.Load(Saved,now)==null);
            plan.Queued();
            var next=new TurnRef(plan.Current.Thread,Guid.NewGuid());
            plan.Step(new(next,Phase.Running),full,now);
            Require(plan.Current==next&&!plan.Closed&&plan.Checkpoint()==null);
            plan.Written(next,low,now);
            plan.Step(Done(next,now.ToUnixTimeSeconds()),low,now);
            store.Save(plan.Checkpoint()!,Saved);
            Require(Load().Current==next);
            store.Clear();
            Require(store.Load(Saved,now)==null);
            data[^1]^=1;
            File.WriteAllBytes(path,data);
            Reject(()=>Load());
            store.Clear();
            var weekly=full with{Windows=[new(10080,55,now.AddDays(1))]};
            var off=Saved with{Enabled=false};
            var empty=new AutoContinue(next,off with{Target=TurnRef.Fingerprint(next.Thread)},weekly,true,false,now);
            var failure=Done(next,now.ToUnixTimeSeconds()) with{State=Phase.Failed,Limit=true,Unfinished=false};
            empty.Step(failure,weekly,now);
            store.Save(empty.Checkpoint()!,off);
            var restart=store.Load(off,now)!;
            Require(restart.Exhaust&&!restart.Repeat&&restart.Step(failure,weekly,now)==null&&!restart.Closed);
            store.Clear();
            Console.WriteLine("restart process, encryption, scope, edits, account, fresh reads, consume once, repeat, cancel, tamper and weekly exhaustion passed");
        }
        finally{temp.Delete(true);}
    }
}
