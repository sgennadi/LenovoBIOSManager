using LenovoBiosManager.Core;

internal static class EnterpriseInventoryFixture
{
    internal static async Task Test(Action<bool,string> check)
    {
        const string domain="example.invalid",scope="DC=example,DC=invalid";
        string owner=new('A',64),other=new('B',64);
        var rows=Enumerable.Range(0,2401).Select(i=>new DirectoryComputer($"pc{i:D5}",$"pc{i:D5}.{domain}",
            $"CN=pc{i:D5},{scope}","Windows 11",true){ObjectGuid=Guid.NewGuid(),LastLogonUtc=DateTimeOffset.UtcNow.AddDays(-i%400)}).ToArray();
        var roster=new DirectoryInventoryReport("Complete","Fixture","dc.example.invalid",domain,scope,rows);
        var duplicate=roster with{Computers=[..rows,rows[0] with{Enabled=false}]};
        check(!EnterpriseInventoryStore.AuthorizedTargets(duplicate).Contains(rows[0].DnsHostName),"enterprise duplicate identity excluded even when one account disabled");
        var ambiguousId=roster with{Computers=[..rows,rows[0] with{Name="other",DnsHostName="other.example.invalid"}]};
        check(!EnterpriseInventoryStore.AuthorizedTargets(ambiguousId).Contains(rows[0].DnsHostName)&&
            !EnterpriseInventoryStore.AuthorizedTargets(ambiguousId).Contains("other.example.invalid"),"duplicate AD object GUID blocks both targets");
        check(!EnterpriseInventoryStore.AuthorizedTargets(roster with{Computers=[rows[0] with{ObjectGuid=null}]}).Any(),
            "missing stable AD identity cannot enter enterprise queue");
        var clock=DateTimeOffset.UtcNow;
        check(DirectoryInventoryPolicy.MatchesActivity(rows[0] with{LastLogonUtc=clock.AddDays(-180)},"180+ days",clock)&&
            !DirectoryInventoryPolicy.MatchesActivity(rows[0] with{LastLogonUtc=clock.AddDays(-180)},"Recent (<90 days)",clock)&&
            DirectoryInventoryPolicy.MatchesActivity(rows[0] with{LastLogonUtc=null},"Unknown / never",clock),
            "replicated last-logon activity is filtered without inferring online state");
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
            var removed=rows.Last();var recreated=rows[^2];
            var fresh=roster with{Computers=rows.Select(r=>r==removed?r with{Enabled=false}:
                r==recreated?r with{ObjectGuid=Guid.NewGuid()}:r).ToArray()};
            int resumedReads=0;
            var final=await reopened.RunAsync(job.Id,fresh,"",owner,t=>{
                Interlocked.Increment(ref resumedReads);
                if(t==removed.DnsHostName||t==recreated.DnsHostName)throw new Exception("Disabled or recreated target queried.");
                return new("Complete","Fixture",t);
            });
            check(final.Job.Pending==0&&final.Job.Other==2&&final.Job.Complete==2399&&
                resumedReads==before.Pending-2,"resume never rereads committed targets; disabled and recreated accounts skipped");
            var tail=reopened.Rows(job.Id,2399,2);
            check(tail[0].Status=="IdentityChanged"&&tail[0].ObjectGuid==recreated.ObjectGuid&&tail[1].Status=="Skipped",
                "paged durable result readback preserves original AD object GUID");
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
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var largeRows=Enumerable.Range(0,EnterpriseInventoryStore.MaxTargets).Select(i=>new DirectoryComputer(
                $"large{i:D6}",$"large{i:D6}.{domain}",$"CN=large{i:D6},{scope}","Windows 11",true){ObjectGuid=Guid.NewGuid()}).ToArray();
            var largeRoster=roster with{Computers=largeRows};
            var large=reopened.Create(largeRoster,"large",owner,largeRows.Select(r=>r.DnsHostName));
            check(large.Total==100000&&large.Pending==100000&&reopened.Rows(large.Id,99999,1).Single().Target==largeRows[^1].DnsHostName,
                "SQLite stores and pages 100,000 distinct authorized AD objects");
            Console.WriteLine("Enterprise 100,000-target persistence and page fixture: "+timer.Elapsed);
            using var largePause=new CancellationTokenSource();
            int active=0,peak=0,observed=0;
            var first=await reopened.RunAsync(large.Id,largeRoster,"large",owner,t=>{
                int current=Interlocked.Increment(ref active);
                int previous;
                do{previous=Volatile.Read(ref peak);}while(current>previous&&Interlocked.CompareExchange(ref peak,current,previous)!=previous);
                try
                {
                    Thread.Sleep(1);
                    if(Interlocked.Increment(ref observed)==260)largePause.Cancel();
                    return new("Complete","Fixture",t);
                }
                finally{Interlocked.Decrement(ref active);}
            },8,null,largePause.Token);
            check(peak<=8&&observed==first.Job.Processed&&first.Job.Pending>99000,
                "100,000-target job starts only bounded workers and persists pause checkpoint");
        }
        finally{Directory.Delete(dir,true);}
    }
}
