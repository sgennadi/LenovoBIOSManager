using LenovoBiosManager.Core;

internal static class DirectoryRefreshFixture
{
    internal static void Test(Action<bool,string> check)
    {
        // Compare every transition against a complete recount, including repeated
        // observations and uncounted states (disabled, WMI failure, etc.).
        var states=Enumerable.Repeat("Not checked",100000).ToArray();
        var counts=RosterAccessCounts.From(states);
        check(counts==new RosterAccessCounts(0,0,0,100000),"100k initial roster access summary");
        string[] transitions=["Online","No access","No response","WMI unavailable","Online","Online","Not checked"];
        for(int i=0;i<transitions.Length;i++)
        {
            int row=i%3;
            counts=counts.Change(states[row],transitions[i]);
            states[row]=transitions[i];
            check(counts==RosterAccessCounts.From(states),"incremental access count matches full recount");
        }
        check(RosterAccessCounts.From(new[]{"Disabled","Unknown","Not eligible"})==default&&
            RosterAccessCounts.From(Array.Empty<string>())==default,"non-summary states and empty roster do not inflate access totals");
        var scope=new RosterScope("operator","dc.example.invalid",Guid.NewGuid(),"example.invalid","DC=example,DC=invalid","");
        DirectoryComputer Pc(int i)=>new($"pc{i:D6}",$"pc{i:D6}.example.invalid",$"CN=pc{i:D6},"+scope.BaseDn,"Windows",true)
            {ObjectGuid=Guid.NewGuid(),UsnChanged=i+1};
        DirectoryInventoryReport Report(params DirectoryComputer[] rows)=>new("Complete","fixture",scope.Controller,scope.Domain,scope.BaseDn,rows);
        DirectoryComputer Key(DirectoryComputer row)=>row with{Name="",DnsHostName="",OperatingSystem="",Enabled=null};
        var all=Enumerable.Range(0,100000).Select(Pc).ToArray();
        int filterVisits=0;
        var filter=new DirectoryStaticFilterCache<DirectoryComputer>(row=>{filterVisits++;return row;});
        check(ReferenceEquals(filter.Get(all,"  ","All OS","All accounts"),all)&&filterVisits==0,
            "unfiltered AD paging uses the existing roster without a traversal");
        var firstMatches=filter.Get(all,"pc000","Windows","Enabled");
        check(firstMatches.Length==1000&&filterVisits==100000,"static filter runs exactly once for the initial 100k roster");
        check(ReferenceEquals(firstMatches,filter.Get(all," pc000 ","Windows","Enabled"))&&filterVisits==100000,
            "paging reuses identical normalized static filters without scanning the roster");
        check(filter.Get(all,"pc000","Linux","Enabled").Length==0&&filterVisits==200000,
            "changing OS invalidates static matches");
        var replacement=all.Take(3).Select(row=>row with{Enabled=false}).ToArray();
        check(filter.Get(replacement,"pc000","Windows","Enabled").Length==0&&filterVisits==200003,
            "new AD roster cannot reuse previous eligible matches");
        var disabled=filter.Get(replacement,"pc000","Windows","Disabled");
        check(disabled.Length==3&&filterVisits==200006,"account filter uses the new AD data");
        filter.Clear();
        check(!ReferenceEquals(disabled,filter.Get(replacement,"pc000","Windows","Disabled"))&&filterVisits==200009,
            "clearing a directory session discards the static filter cache");
        // Scope checks must retain the existing 50-target batching and stop
        // immediately before subsequent batches on cancellation or auth failure.
        var sweepTargets=all.Take(107).Select(row=>row.DnsHostName).ToArray();
        var batches=new List<int>();
        int observations=0;
        Task ProbeBatch(IEnumerable<string> targets,Action<DirectoryAccessObservation> report,CancellationToken token)
        {
            var batch=targets.ToArray();batches.Add(batch.Length);
            foreach(string target in batch)
            {
                if(token.IsCancellationRequested)break;
                report(new(target,"No access","Synthetic ordinary access denial",DateTimeOffset.UtcNow));
            }
            return Task.CompletedTask;
        }
        bool authenticationStopped=DirectoryAccess.CheckScopeAsync(sweepTargets,ProbeBatch,_=>observations++).GetAwaiter().GetResult();
        check(!authenticationStopped&&batches.SequenceEqual(new[]{50,50,7})&&observations==107,
            "filtered status scope uses bounded pages and ordinary access denial does not stop the sweep");
        using(var cancel=new CancellationTokenSource())
        {
            batches.Clear();observations=0;
            DirectoryAccess.CheckScopeAsync(sweepTargets,ProbeBatch,_=>{observations++;cancel.Cancel();},cancel.Token).GetAwaiter().GetResult();
            check(batches.SequenceEqual(new[]{50})&&observations==1,"scope cancellation stops queued batches");
        }
        batches.Clear();observations=0;
        Task AuthBatch(IEnumerable<string> targets,Action<DirectoryAccessObservation> report,CancellationToken token)
        {
            batches.Add(targets.Count());
            report(new(targets.First(),"No access","Synthetic logon refusal",DateTimeOffset.UtcNow)
                {Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){HResult=unchecked((int)0x8007052E)}});
            check(token.IsCancellationRequested,"authentication refusal immediately cancels queued page work");
            return Task.CompletedTask;
        }
        authenticationStopped=DirectoryAccess.CheckScopeAsync(sweepTargets,AuthBatch,_=>observations++).GetAwaiter().GetResult();
        check(authenticationStopped&&batches.SequenceEqual(new[]{50})&&observations==1,"credential failure stops later scope batches");
        var exportFolder=Path.Combine(Path.GetTempPath(),"lenovo-roster-export-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportFolder);
        try
        {
            string output=Path.Combine(exportFolder,"roster.json");
            JsonReportExport.WriteNew(output,Report(all));
            using(var input=File.OpenRead(output))
            {
                var decoded=System.Text.Json.JsonSerializer.Deserialize<DirectoryInventoryReport>(input,Codec.Json);
                check(decoded?.Computers?.Length==100000&&decoded.Computers[0]==all[0]&&decoded.Computers[^1]==all[^1],
                    "100k JSON report round trips the complete AD roster");
            }
            long length=new FileInfo(output).Length;
            bool refused=false;
            try{JsonReportExport.WriteNew(output,Report());}catch(IOException){refused=true;}
            check(refused&&new FileInfo(output).Length==length,"JSON export refuses to replace an existing report");
            string failed=Path.Combine(exportFolder,"failed.json");
            bool failure=false;
            try{JsonReportExport.WriteNew(failed,new{Unsupported=(Action)(()=>{})});}catch(NotSupportedException){failure=true;}
            check(failure&&!File.Exists(failed)&&Directory.GetFiles(exportFolder).SequenceEqual(new[]{output}),
                "failed JSON serialization leaves neither a partial report nor staging file");
        }
        finally{Directory.Delete(exportFolder,true);}
        var cache=DirectoryRosterRefresh.Capture(scope,Report(all))!;
        var same=cache.Reconcile(scope,Report(all.Select(Key).ToArray()),_=>throw new Exception("unexpected detail read"));
        check(same?.Computers?.Length==100000&&same.Computers[0]==all[0],"unchanged 100k AD roster needs no detail queries");
        var changed=all[1] with{UsnChanged=100001,Enabled=false};
        var recreated=Pc(2);
        var moved=all[3] with{DistinguishedName="CN=pc000003,OU=Lab,"+scope.BaseDn};
        var expected=new[]{changed,recreated,moved};
        var membership=Report(Key(all[0]),Key(changed),Key(recreated),Key(moved));
        var result=cache.Reconcile(scope,membership,ids=>{
            check(ids.Length==3&&ids.ToHashSet().SetEquals(expected.Select(r=>r.ObjectGuid!.Value)),"only changed, recreated and moved objects require detail reads");
            return Report(expected);
        });
        check(result?.Computers?.SequenceEqual(new[]{all[0],changed,recreated,moved})==true,
            "refresh drops departed objects and never inherits old state by hostname");
        check(cache.Reconcile(scope,Report(),_=>throw new Exception())?.Computers?.Length==0,"empty AD scope clears stale entries");
        check(new[]{scope with{Owner="other"},scope with{Controller="other.example.invalid"},scope with{Invocation=Guid.NewGuid()},
            scope with{BaseDn="OU=Lab,"+scope.BaseDn},scope with{Prefix="lab"},scope with{Domain="other.invalid"}}
            .All(s=>!cache.Matches(s)),"session, DC restore, domain, OU and prefix changes invalidate cache");
        check(cache.Reconcile(scope,membership with{Status="Partial"},_=>throw new Exception())==null&&
            cache.Reconcile(scope,Report(all[0],all[0]),_=>throw new Exception())==null&&
            cache.Reconcile(scope,Report(all[0] with{UsnChanged=null}),_=>throw new Exception())==null,
            "ambiguous or incomplete AD membership cannot reuse a previous roster");
        check(cache.Reconcile(scope,membership,_=>Report(changed,recreated))==null&&
            cache.Reconcile(scope,membership,_=>Report(changed,recreated,moved with{UsnChanged=999}))==null&&
            cache.Reconcile(scope,membership,_=>Report(changed,recreated,moved with{DnsHostName=all[0].DnsHostName}))==null,
            "missing, racing and duplicate DNS results require a fresh full query");
        var many=Enumerable.Range(100000,501).Select(Pc).ToArray();
        int calls=0;
        var batched=cache.Reconcile(scope,Report(many[..500]),ids=>{
            calls++;return Report(many.Where(r=>ids.Contains(r.ObjectGuid!.Value)).ToArray());
        });
        check(batched?.Computers?.Length==500&&calls==5&&cache.Reconcile(scope,Report(many),_=>throw new Exception())==null,
            "detail reads use batches of 100 and fall back above 500 changes");
    }
}
