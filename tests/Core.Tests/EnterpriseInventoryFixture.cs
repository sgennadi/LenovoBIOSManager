using LenovoBiosManager.Core;
using Microsoft.Data.Sqlite;

internal static class EnterpriseInventoryFixture
{
    internal static async Task Test(Action<bool,string> check)
    {
        TestMigration(check,1);
        TestMigration(check,2);
        await TestHistory(check);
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
            bool missing=false;
            try{EnterpriseInventoryStore.OpenReadOnly(path);}catch(SqliteException){missing=true;}
            check(missing&&!File.Exists(path),"offline dashboard never creates a missing database");
            missing=false;
            try{EnterpriseInventoryStore.OpenExistingWritable(path);}catch(SqliteException){missing=true;}
            check(missing&&!File.Exists(path),"unattended worker never creates a missing inventory database");
            var store=new EnterpriseInventoryStore(path);
            var job=store.Create(roster,"",owner,rows.Select(r=>r.DnsHostName));
            check(job.Total==2401&&job.Pending==2401,"durable queue accepts thousands of explicitly authorized targets");
            check(store.List(owner,domain,scope,"").Length==1&&store.List(other,domain,scope,"").Length==0,"job list scoped to operator and AD selection");
            var serviceStore=EnterpriseInventoryStore.OpenExistingWritable(path);
            var request=new EnterpriseInventoryWorkerRequest(job.Id,"dc.example.invalid",4);
            check(EnterpriseInventoryWorker.Check(serviceStore,request,owner)==job,"service check selects only the saved exact owner and job");
            int workerCalls=0;
            Task<EnterpriseInventoryProgress> SimulatedWorker(Guid id,string dc,int degree,CancellationToken token)
            {
                workerCalls++;
                check(id==job.Id&&dc==request.Controller&&degree==4,"single approved job delegates its exact validated parameters");
                return Task.FromResult(new EnterpriseInventoryProgress(job,"Simulated partial stop"));
            }
            bool deniedWorker=false;
            try{await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,request,other,SimulatedWorker,CancellationToken.None);}
            catch(UnauthorizedAccessException){deniedWorker=true;}
            check(deniedWorker&&workerCalls==0,"worker denies a different owner before any adapter call");
            deniedWorker=false;
            try{await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,request with{Controller="dc.other.invalid"},owner,SimulatedWorker,CancellationToken.None);}
            catch(InvalidOperationException){deniedWorker=true;}
            check(deniedWorker&&workerCalls==0,"worker refuses an explicit controller outside the saved job domain");
            int invalidRequests=0;
            foreach(var bad in new[]{request with{JobId=Guid.Empty},request with{Parallelism=9},request with{Controller="192.0.2.1"}})
                try{await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,bad,owner,SimulatedWorker,CancellationToken.None);}
                catch(ArgumentException){invalidRequests++;}
            check(invalidRequests==3&&workerCalls==0,"worker rejects invalid explicit GUID, concurrency and controller");
            using(var stopBeforeStart=new CancellationTokenSource())
            {
                stopBeforeStart.Cancel();
                bool cancelled=false;
                try{await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,request,owner,SimulatedWorker,stopBeforeStart.Token);}
                catch(OperationCanceledException){cancelled=true;}
                check(cancelled&&workerCalls==0,"worker honours a stop before processing the job");
            }
            var workerResult=await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,request,owner,SimulatedWorker,CancellationToken.None);
            check(workerCalls==1&&workerResult.Job.Pending==job.Pending&&serviceStore.Get(job.Id)==job,
                "a partial worker result stops once without retry or creating an inventory job");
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
            var finishedWorker=await EnterpriseInventoryWorker.RunOnceAsync(serviceStore,request,owner,SimulatedWorker,CancellationToken.None);
            check(workerCalls==1&&finishedWorker.Job==final.Job&&finishedWorker.Reason.StartsWith("Already finished"),
                "already finished service job never revalidates AD or invokes the scan adapter");
            var tail=reopened.Rows(job.Id,2399,2);
            check(tail[0].Status=="IdentityChanged"&&tail[0].ObjectGuid==recreated.ObjectGuid&&tail[1].Status=="Skipped",
                "paged durable result readback preserves original AD object GUID");
            check(final.Job.Count(EnterpriseInventoryFilter.Review)==2&&
                reopened.Rows(job.Id,0,100,EnterpriseInventoryFilter.Review).SequenceEqual(tail)&&
                reopened.Rows(job.Id,0,100,EnterpriseInventoryFilter.Pending).Length==0&&
                reopened.Rows(job.Id,2398,100,EnterpriseInventoryFilter.Complete).Single().Target==rows[2398].DnsHostName,
                "status filters return all matching rows across pages and respect empty results");
            var reviewPage=reopened.ReadPage(job.Id,owner,domain,scope,"",100,100,EnterpriseInventoryFilter.Review);
            var emptyPage=reopened.ReadPage(job.Id,owner,domain,scope,"",100,100,EnterpriseInventoryFilter.Pending);
            check(reviewPage.Job==final.Job&&reviewPage.Offset==0&&reviewPage.Rows.SequenceEqual(tail)&&!reviewPage.CanRetry&&
                emptyPage.Offset==0&&emptyPage.Job.Pending==0&&emptyPage.Rows.Length==0,
                "authorized page reads consistent counters, filtered rows and eligibility, clamping a vanished page");
            int deniedPages=0;
            foreach(var (who,where,baseDn,prefixValue) in new[]{
                (other,domain,scope,""),(owner,"other.invalid",scope,""),
                (owner,domain,"OU=Other,"+scope,""),(owner,domain,scope,"other")})
                try{reopened.ReadPage(job.Id,who,where,baseDn,prefixValue);}
                catch(UnauthorizedAccessException){deniedPages++;}
            check(deniedPages==4,"page snapshot denies a different operator, domain, OU or prefix");
            var sample=reopened.Create(roster,"",owner,rows.Take(7).Select(r=>r.DnsHostName));
            var empty=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Firmware);
            check(empty.TotalGroups==0&&empty.IncludedDevices==0&&empty.Rows.Length==0&&empty.FirstCheckedUtc==null&&
                empty.LastCheckedUtc==null,"dashboard omits pending inventory from firmware statistics");
            var clockStart=new DateTimeOffset(2026,2,1,0,0,0,TimeSpan.Zero);
            await reopened.RunAsync(sample.Id,roster,"",owner,t=>{
                int i=Array.FindIndex(rows,r=>r.DnsHostName==t);
                var stamp=clockStart.AddMinutes(i);
                return new RemoteInventoryReport(i switch{2=>"Partial",4=>"Unavailable",5=>"NotLenovo",_=>"Complete"},"Fixture",t,
                    new Inventory(i switch{5=>"OTHER",6=>"",_=>" Lenovo "},i==3?" Unknown ":" M70 ",i switch{
                        2=>"v2",3=>"",_=>"v1"},0,[],[],[],stamp)){Diagnostic=new RemoteDiagnostic(stamp){
                        HResult=i==4?unchecked((int)0x800706BA):null}};
            });
            var models=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Models);
            check(models.IncludedDevices==4&&models.TotalGroups==2&&models.Rows[0]==new EnterpriseDashboardRow("M70","",3)&&
                models.Rows[1].Label=="(Unknown model)"&&models.FirstCheckedUtc==clockStart.ToString("O")&&
                models.LastCheckedUtc==clockStart.AddMinutes(6).ToString("O"),"dashboard uses only Lenovo reads, preserving unknown models and job times");
            var firmware=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Firmware,0,1);
            var rest=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Firmware,1,2);
            var pastEnd=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Firmware,3,1);
            check(firmware.TotalGroups==3&&firmware.IncludedDevices==4&&firmware.Rows.Single()==new EnterpriseDashboardRow("M70","v1",2)&&
                rest.Rows.Select(r=>r.Detail).SequenceEqual(new[]{"(Unknown BIOS)","v2"})&&pastEnd.TotalGroups==3&&
                pastEnd.IncludedDevices==4&&pastEnd.Rows.Length==0,"firmware paging preserves full totals and stable ordering");
            var review=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Diagnostics);
            check(review.IncludedDevices==review.Job.Other&&review.Rows.Select(r=>r.Detail).SequenceEqual(new[]{"(No HRESULT)","0x800706BA"}),
                "diagnostics isolate review rows and render signed HRESULTs");
            var comparison=reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Changes);
            check(comparison.Rows.SequenceEqual(new[]{new EnterpriseDashboardRow("No baseline","",3),new EnterpriseDashboardRow("Unknown BIOS","",1)}),
                "dashboard distinguishes absent history and unknown current firmware");
            blocked=false;
            try{reopened.Dashboard(sample.Id,other,EnterpriseDashboardGroup.Status);}catch(UnauthorizedAccessException){blocked=true;}
            check(blocked,"dashboard rejects other operators before aggregating data");
            int invalid=0;
            foreach(var (offset,limit) in new[]{(-1,1),(100000,1),(0,0),(0,501)})
                try{reopened.Dashboard(sample.Id,owner,EnterpriseDashboardGroup.Models,offset,limit);}catch(ArgumentOutOfRangeException){invalid++;}
            check(invalid==4,"dashboard enforces offset and page size limits");
            var mixed=reopened.Create(roster,"",owner,rows.Take(4).Select(r=>r.DnsHostName));
            var mixedResult=await reopened.RunAsync(mixed.Id,roster,"",owner,t=>new(
                t==rows[0].DnsHostName?"NotLenovo":t==rows[1].DnsHostName?"Unavailable":"Complete","Fixture",t));
            check(mixedResult.Job.Total==4&&mixedResult.Job.Pending==0&&mixedResult.Job.Complete==2&&
                mixedResult.Job.NotLenovo==1&&mixedResult.Job.Other==1&&
                reopened.Rows(mixed.Id,0,10,EnterpriseInventoryFilter.NotLenovo).Single().Target==rows[0].DnsHostName,
                "atomic counters distinguish all terminal categories");
            var retrySource=reopened.Create(roster,"",owner,rows.Take(8).Select(r=>r.DnsHostName));
            check(!reopened.HasRetryCandidates(retrySource.Id,owner),"unfinished job cannot be retried");
            blocked=false;
            try{reopened.CreateRetry(retrySource.Id,roster,owner);}catch(InvalidOperationException){blocked=true;}
            check(blocked,"unfinished retry request rejected");
            var retrySourceResult=await reopened.RunAsync(retrySource.Id,roster,"",owner,t=>{
                int index=Array.FindIndex(rows,r=>r.DnsHostName==t);
                return new RemoteInventoryReport(index switch
                {
                    0=>"Unavailable",1=>"Partial",2=>"Unavailable",3=>"Unavailable",4=>"Unavailable",
                    5=>"IdentityMismatch",6=>"NotLenovo",_=>"Complete"
                },"Fixture",t){Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){
                    HResult=index==4?unchecked((int)0x80070005):null}};
            },1);
            var retryRoster=roster with{Computers=rows.Select((r,i)=>i==2?r with{Enabled=false}:
                i==3?r with{ObjectGuid=Guid.NewGuid()}:r).ToArray()};
            check(reopened.HasRetryCandidates(retrySource.Id,owner),"finished job has retryable observations");
            check(reopened.ReadPage(retrySource.Id,owner,domain,scope,"").CanRetry,
                "page snapshot retains existing retry eligibility for an authorized finished job");
            blocked=false;
            try{reopened.CreateRetry(retrySource.Id,retryRoster,other);}catch(UnauthorizedAccessException){blocked=true;}
            check(blocked,"retry requires original operator");
            blocked=false;
            try{reopened.CreateRetry(retrySource.Id,retryRoster with{Status="Partial"},owner);}catch(InvalidDataException){blocked=true;}
            check(blocked,"retry requires a complete AD roster");
            var retry=reopened.CreateRetry(retrySource.Id,retryRoster,owner);
            check(retry.Id!=retrySource.Id&&retry.Total==2&&retry.Pending==2&&
                reopened.Rows(retry.Id,0,10).Select(r=>r.Target).SequenceEqual(rows.Take(2).Select(r=>r.DnsHostName))&&
                reopened.Get(retrySource.Id)==retrySourceResult.Job,
                "retry is an independent job preserving source observations and excluding access denied, disabled, recreated and non-Lenovo targets");
            var retried=await reopened.RunAsync(retry.Id,retryRoster,"",owner,t=>new("Complete","Fixture",t));
            check(retried.Job.Complete==2&&reopened.Get(retrySource.Id)==retrySourceResult.Job&&
                !reopened.HasRetryCandidates(retry.Id,owner),"successful retry preserves source history and disables retry");
            var auth=reopened.Create(roster,"",owner,rows.Take(20).Select(r=>r.DnsHostName));
            int authReads=0;
            var stop=await reopened.RunAsync(auth.Id,roster,"",owner,t=>{
                Interlocked.Increment(ref authReads);
                return new RemoteInventoryReport("Unavailable","Fixture",t){
                    Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){HResult=unchecked((int)0x8007052E)}};
            },1);
            check(authReads==1&&stop.Job.Pending==19&&stop.Reason.StartsWith("Authentication failure"),
                "authentication rejection pauses queue without retries");
            var locked=reopened.Create(roster,"",owner,rows.Take(2).Select(r=>r.DnsHostName));
            var lockStop=await reopened.RunAsync(locked.Id,roster,"",owner,t=>new RemoteInventoryReport("Unavailable","Fixture",t){
                Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){HResult=unchecked((int)0x80070775)}},1);
            check(lockStop.Job.Pending==1&&lockStop.Reason.StartsWith("Authentication failure"),"account lockout stops remaining reads");
            await reopened.RunAsync(locked.Id,roster,"",owner,t=>new("Complete","Fixture",t),1);
            check(!reopened.HasRetryCandidates(locked.Id,owner),"account lockout observation is never included in retry");
            check(RemoteBatchInventory.MaxTargets==200&&RemoteBatchInventory.MaxParallelism==8,
                "enterprise queue does not enlarge existing write or per-batch limits");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var largeRows=Enumerable.Range(0,EnterpriseInventoryStore.MaxTargets).Select(i=>new DirectoryComputer(
                $"large{i:D6}",$"large{i:D6}.{domain}",$"CN=large{i:D6},{scope}","Windows 11",true){ObjectGuid=Guid.NewGuid()}).ToArray();
            var largeRoster=roster with{Computers=largeRows};
            var large=reopened.Create(largeRoster,"large",owner,largeRows.Select(r=>r.DnsHostName));
            check(large.Total==100000&&large.Pending==100000&&reopened.Rows(large.Id,99999,1).Single().Target==largeRows[^1].DnsHostName,
                "SQLite stores and pages 100,000 distinct authorized AD objects");
            var lastPage=reopened.ReadPage(large.Id,owner,domain,scope,"large",99900,100,EnterpriseInventoryFilter.Pending);
            check(lastPage.Job.Pending==100000&&lastPage.Offset==99900&&lastPage.Rows.Length==100&&
                lastPage.Rows[0].Target==largeRows[99900].DnsHostName&&lastPage.Rows[^1].Target==largeRows[^1].DnsHostName&&!lastPage.CanRetry,
                "authorized snapshot reads the 1000th page of 100,000 pending targets without binding the fleet");
            var summary=reopened.Dashboard(large.Id,owner,EnterpriseDashboardGroup.Status);
            check(summary.IncludedDevices==100000&&summary.Rows.Single()==new EnterpriseDashboardRow("Pending","",100000),
                "dashboard counts all 100,000 targets before inventory without loading them into the GUI");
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
            check(peak<=8&&observed==first.Job.Processed&&first.Job.Pending>99000&&
                first.Job.Total==first.Job.Pending+first.Job.Complete+first.Job.NotLenovo+first.Job.Other,
                "100,000-target job starts only bounded workers and persists pause checkpoint");
        }
        finally{Directory.Delete(dir,true);}
    }

    private static async Task TestHistory(Action<bool,string> check)
    {
        string dir=Path.Combine(Path.GetTempPath(),"LBM-history-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path=Path.Combine(dir,"inventory.sqlite"),owner=new('A',64),other=new('B',64);
            const string domain="example.invalid",scope="DC=example,DC=invalid";
            Guid identity=Guid.NewGuid();
            var pc=new DirectoryComputer("pc","pc.example.invalid","CN=pc,"+scope,"Windows 11",true){ObjectGuid=identity};
            var renamed=pc with{Name="pc-renamed",DnsHostName="pc-renamed.example.invalid",DistinguishedName="CN=pc-renamed,"+scope};
            var roster=new DirectoryInventoryReport("Complete","Fixture","dc.example.invalid",domain,scope,[pc]);
            var changed=roster with{Computers=[renamed]};
            var store=new EnterpriseInventoryStore(path);
            var time=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
            async Task<EnterpriseInventoryJob> Observe(DirectoryInventoryReport input,string user,string prefix,string bios,int day)
            {
                var target=input.Computers!.Single().DnsHostName;
                var job=store.Create(input,prefix,user,[target]);
                await store.RunAsync(job.Id,input,prefix,user,t=>new RemoteInventoryReport("Complete","Fixture",t,
                    new Inventory("LENOVO","Fixture",bios,0,[],[],[],time.AddDays(day))){
                    Diagnostic=new RemoteDiagnostic(time.AddDays(day))},1);
                return job;
            }
            var old=await Observe(roster,owner,"","1.0",0);
            var recent=await Observe(changed,owner,"","2.0",1);
            await Observe(roster,other,"","OTHER",2);
            await Observe(roster,owner,"pc","PREFIX",3);
            var sub=roster with{BaseDn="OU=lab,"+scope,Computers=[pc with{DistinguishedName="CN=pc,OU=lab,"+scope}]};
            await Observe(sub,owner,"","SCOPE",4);
            var recreated=roster with{Computers=[pc with{ObjectGuid=Guid.NewGuid()}]};
            await Observe(recreated,owner,"","RECREATED",5);
            store.Create(changed,"",owner,[renamed.DnsHostName]);
            var offline=EnterpriseInventoryStore.OpenReadOnly(path);
            var scopes=offline.DashboardScopes(owner);
            check(scopes.Length==3&&offline.DashboardScopes(other).Length==1&&offline.DashboardScopes(new string('C',64)).Length==0&&
                offline.List(owner,domain,scope,"").Length==4&&offline.Dashboard(recent.Id,owner,EnterpriseDashboardGroup.Changes).Rows.Single().Label=="Changed",
                "offline dashboard isolates operator, base DN and prefix and reads a current WAL snapshot");
            bool refused=false;
            try{offline.Create(roster,"",owner,[pc.DnsHostName]);}catch(InvalidOperationException){refused=true;}
            check(refused,"read-only dashboard store rejects inventory creation");
            var history=store.History(recent.Id,renamed.DnsHostName,owner);
            check(history.ObjectGuid==identity&&history.Total==2&&history.Observations.Length==2&&
                history.Observations[0].Bios=="2.0"&&history.Observations[0].Target==renamed.DnsHostName&&
                history.Observations[1].Bios=="1.0"&&history.Observations[1].Target==pc.DnsHostName,
                "BIOS history follows unchanged AD GUID across renames, excludes other operators/scopes/prefixes/recreated objects and pending rows");
            check(store.History(old.Id,pc.DnsHostName,owner,1,1).Observations.Single().JobId==old.Id,
                "BIOS history paging uses stable newest-first ordering");
            bool denied=false;
            try{store.History(old.Id,pc.DnsHostName,other);}catch(UnauthorizedAccessException){denied=true;}
            check(denied,"BIOS history rejects another operator's source job");
            denied=false;
            try{store.History(old.Id,renamed.DnsHostName,owner);}catch(UnauthorizedAccessException){denied=true;}
            check(denied,"BIOS history requires a real source row");
            check(store.Dashboard(old.Id,owner,EnterpriseDashboardGroup.Changes).Rows.Single().Label=="No baseline"&&
                store.Dashboard(recent.Id,owner,EnterpriseDashboardGroup.Changes).Rows.Single().Label=="Changed",
                "dashboard compares only strictly earlier observations across AD renames");
            // Reconstruct the preceding schema by removing only the v4 index.
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
            {
                db.Open();using var cmd=db.CreateCommand();
                cmd.CommandText="DROP INDEX bios_history_guid; PRAGMA user_version=3;";
                cmd.ExecuteNonQuery();
            }
            refused=false;
            try{EnterpriseInventoryStore.OpenReadOnly(path);}catch(InvalidDataException){refused=true;}
            check(refused,"opening old inventory for offline reporting never runs a migration");
            var migrated=new EnterpriseInventoryStore(path);
            var migratedHistory=migrated.History(old.Id,pc.DnsHostName,owner);
            check(migratedHistory.Observations.SequenceEqual(history.Observations)&&
                migrated.Get(recent.Id).Complete==1&&new EnterpriseInventoryStore(path).History(old.Id,pc.DnsHostName,owner).Total==2,
                "v3 to v4 index migration preserves observation history and counters");
            var same=await Observe(roster,owner,"","2.0",6);
            check(migrated.Dashboard(same.Id,owner,EnterpriseDashboardGroup.Changes).Rows.Single().Label=="Unchanged",
                "firmware comparisons isolate owner, scope, prefix and recreated AD accounts");
        }
        finally{Directory.Delete(dir,true);}
    }

    private static void TestMigration(Action<bool,string> check,int version)
    {
        string folder=Path.Combine(Path.GetTempPath(),"LBM-migration-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file=Path.Combine(folder,"inventory.sqlite");
            string id=Guid.NewGuid().ToString("N");
            string owner=new('A',64);
            Guid objectId=Guid.NewGuid();
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString()))
            {
                db.Open();
                using var cmd=db.CreateCommand();
                cmd.CommandText="""
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE jobs(id TEXT PRIMARY KEY,domain TEXT NOT NULL,base_dn TEXT NOT NULL,
                        prefix TEXT NOT NULL,owner_key TEXT NOT NULL,created_utc TEXT NOT NULL);
                    CREATE TABLE targets(job_id TEXT NOT NULL REFERENCES jobs(id),target TEXT NOT NULL,
                        status TEXT NOT NULL DEFAULT 'Pending',manufacturer TEXT NOT NULL DEFAULT '',
                        model TEXT NOT NULL DEFAULT '',bios TEXT NOT NULL DEFAULT '',
                        settings INTEGER NOT NULL DEFAULT 0,hresult INTEGER,checked_utc TEXT,
                        PRIMARY KEY(job_id,target));
                    CREATE INDEX pending_targets ON targets(job_id,status,target);
                    INSERT INTO jobs VALUES($id,'example.invalid','DC=example,DC=invalid','',$owner,'2026-01-01T00:00:00Z');
                    INSERT INTO targets(job_id,target,status,model,bios,settings) VALUES
                        ($id,'pc1.example.invalid','Complete','Fixture','1.0',5),
                        ($id,'pc2.example.invalid','Pending','','',0),
                        ($id,'pc3.example.invalid','NotLenovo','','',0),
                        ($id,'pc4.example.invalid','Unavailable','','',0);
                    """;
                cmd.Parameters.AddWithValue("$id",id);
                cmd.Parameters.AddWithValue("$owner",owner);
                cmd.ExecuteNonQuery();
                cmd.CommandText=version==2?
                    "ALTER TABLE targets ADD COLUMN object_guid TEXT; UPDATE targets SET object_guid=$guid WHERE target='pc2.example.invalid'; PRAGMA user_version=2;":
                    "PRAGMA user_version=1;";
                cmd.Parameters.AddWithValue("$guid",objectId.ToString("N"));
                cmd.ExecuteNonQuery();
            }
            bool workerRefused=false;
            try{EnterpriseInventoryStore.OpenExistingWritable(file);}catch(InvalidDataException){workerRefused=true;}
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString()))
            {
                db.Open();using var cmd=db.CreateCommand();cmd.CommandText="PRAGMA user_version";
                check(workerRefused&&Convert.ToInt32(cmd.ExecuteScalar())==version,"service open rejects older schema without changing it");
            }
            var store=new EnterpriseInventoryStore(file);
            var job=store.Get(Guid.ParseExact(id,"N"));
            var complete=store.Rows(job.Id,0,1,EnterpriseInventoryFilter.Complete).Single();
            var pending=store.Rows(job.Id,0,1,EnterpriseInventoryFilter.Pending).Single();
            check(job.Total==4&&job.Pending==1&&job.Complete==1&&job.NotLenovo==1&&job.Other==1&&
                complete.Model=="Fixture"&&complete.Bios=="1.0"&&complete.Settings==5&&
                pending.ObjectGuid==(version==2?objectId:(Guid?)null),
                $"migration v{version} preserves observations, object binding and counters");
            check(new EnterpriseInventoryStore(file).Get(job.Id)==job,"reopening migrated database is idempotent");
            var roster=new DirectoryInventoryReport("Complete","Fixture","dc.example.invalid","example.invalid","DC=example,DC=invalid",
                [new DirectoryComputer("pc2","pc2.example.invalid","CN=pc2,DC=example,DC=invalid","Windows 11",true){ObjectGuid=objectId}]);
            int calls=0;
            var result=store.RunAsync(job.Id,roster,"",owner,t=>{Interlocked.Increment(ref calls);return new("Complete","Fixture",t);},1).GetAwaiter().GetResult();
            check(result.Job.Pending==0&&result.Job.Complete==(version==2?2:1)&&result.Job.Other==(version==2?1:2)&&
                calls==(version==2?1:0),"migrated counters update without reading unbound legacy targets");
        }
        finally{Directory.Delete(folder,true);}
    }
}

