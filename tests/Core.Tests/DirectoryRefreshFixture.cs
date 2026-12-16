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
