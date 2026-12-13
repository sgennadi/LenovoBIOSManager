using LenovoBiosManager.Core;

internal static class EnterpriseInventoryFixture
{
    internal static async Task Test(Action<bool,string> check)
    {
        const string domain="example.invalid",scope="DC=example,DC=invalid";
        string owner=new('A',64),other=new('B',64);
        var rows=Enumerable.Range(0,2401).Select(i=>new DirectoryComputer($"pc{i:D5}",$"pc{i:D5}.{domain}",
            $"CN=pc{i:D5},{scope}","Windows 11",true)).ToArray();
        var roster=new DirectoryInventoryReport("Complete","Fixture","dc.example.invalid",domain,scope,rows);
        var duplicate=roster with{Computers=[..rows,rows[0] with{Enabled=false}]};
        check(!EnterpriseInventoryStore.AuthorizedTargets(duplicate).Contains(rows[0].DnsHostName),"enterprise duplicate identity excluded even when one account disabled");
        string dir=Path.Combine(Path.GetTempPath(),"LBM-enterprise-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path=Path.Combine(dir,"inventory.sqlite");
            var store=new EnterpriseInventoryStore(path);
            var job=store.Create(roster,"",owner,rows.Select(r=>r.DnsHostName));
            check(job.Total==2401&&job.Pending==2401,"durable queue accepts thousands of explicitly authorized targets");
            check(store.List(owner,domain,scope,"").Length==1&&store.List(other,domain,scope,"").Length==0,"job list scoped to operator and AD selection");
            bool blocked=false;
            try{await store.RunAsync(job.Id,roster with{Status="Partial"},"",owner,_=>throw new Exception());}catch(InvalidDataException){blocked=true;}
            check(blocked&&store.Get(job.Id).Pending==2401,"partial AD snapshot cannot resume queue");
            blocked=false;
            try{await store.RunAsync(job.Id,roster,"",other,_=>throw new Exception());}catch(UnauthorizedAccessException){blocked=true;}
            check(blocked,"different operator cannot resume queue");
            using var pause=new CancellationTokenSource();
            int reads=0;
            var paused=await store.RunAsync(job.Id,roster,"",owner,t=>{
                if(Interlocked.Increment(ref reads)==205)pause.Cancel();
                return new("Complete","Fixture",t);
            },4,null,pause.Token);
            check(paused.Job.Pending>0&&paused.Job.Processed>=200&&paused.Job.Complete==paused.Job.Processed,
                "pause preserves completed checkpoints and pending rows");
            var reopened=new EnterpriseInventoryStore(path);
            var before=reopened.Get(job.Id);
            check(before==paused.Job,"reopened SQLite database retains job state");
            var removed=rows.Last();
            var fresh=roster with{Computers=rows.Select(r=>r==removed?r with{Enabled=false}:r).ToArray()};
            int resumedReads=0;
            var final=await reopened.RunAsync(job.Id,fresh,"",owner,t=>{
                Interlocked.Increment(ref resumedReads);
                if(t==removed.DnsHostName)throw new Exception("Disabled target queried.");
                return new("Complete","Fixture",t);
            });
            check(final.Job.Pending==0&&final.Job.Other==1&&final.Job.Complete==2400&&
                resumedReads==before.Pending-1,"resume never rereads committed targets; disabled account skipped");
            check(reopened.Rows(job.Id,2400,1).Single().Status=="Skipped","paged durable result readback");
            var auth=reopened.Create(roster,"",owner,rows.Take(20).Select(r=>r.DnsHostName));
            int authReads=0;
            var stop=await reopened.RunAsync(auth.Id,roster,"",owner,t=>{
                Interlocked.Increment(ref authReads);
                return new RemoteInventoryReport("Unavailable","Fixture",t){
                    Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){HResult=unchecked((int)0x8007052E)}};
            },1);
            check(authReads==1&&stop.Job.Pending==19&&stop.Reason.StartsWith("Authentication failure"),
                "authentication rejection pauses queue without retries");
            check(RemoteBatchInventory.MaxTargets==200&&RemoteBatchInventory.MaxParallelism==8,
                "enterprise queue does not enlarge existing write or per-batch limits");
        }
        finally{Directory.Delete(dir,true);}
    }
}
