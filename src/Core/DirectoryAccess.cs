namespace LenovoBiosManager.Core;

public sealed record DirectoryAccessObservation(string Target,string State,string Detail,DateTimeOffset CheckedUtc)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RemoteDiagnostic? Diagnostic{get;init;}
}

public static class DirectoryAccess
{
    // Seven page workers leave one slot for an explicit priority BIOS read.
    public const int MaxParallelism=7;
    public static string ClassifyFailure(int hresult,bool identityVerified)=>unchecked((uint)hresult) switch
    {
        0x80070005 or 0x80041003 or 0x80041062 or 0x8007052E or 0x8009030C=>"No access",
        0x800706BA or 0x800706BE or 0x800705B4=>identityVerified?"WMI unavailable":"No response",
        0x8004100E or 0x80041010 or 0x80041064=>"WMI unavailable",
        0x80090322 or 0x8009030E=>"Authentication issue",
        _=>"Unknown"
    };
    public static bool Eligible(DirectoryComputer item,string domain)=>DirectoryInventoryPolicy.Eligible(item,domain)&&
        item.DnsHostName[(item.DnsHostName.IndexOf('.')+1)..].Equals(domain,StringComparison.OrdinalIgnoreCase);
    public static string InitialState(DirectoryComputer item,string? domain)=>
        item.Enabled==false?"Disabled":domain is not null&&Eligible(item,domain)?"Not checked":"Not eligible";
    public static bool Matches(DirectoryComputer item,string state,string query,string os,string account,string access)
    {
        if(account!="All accounts"&&account!=item.State)return false;
        if(access!="All statuses"&&access!=state)return false;
        if(os!="All OS"&&!item.OperatingSystem.Contains(os,StringComparison.OrdinalIgnoreCase))return false;
        if(string.IsNullOrWhiteSpace(query))return true;
        string term=query.Trim();
        return item.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||item.DnsHostName.Contains(term,StringComparison.OrdinalIgnoreCase)||
            item.OperatingSystem.Contains(term,StringComparison.OrdinalIgnoreCase)||item.DistinguishedName.Contains(term,StringComparison.OrdinalIgnoreCase);
    }

    // Explicit filtered-roster check: each page uses the existing bounded
    // workers. Return true when an authentication issue stops the sweep.
    // The caller owns the credential snapshot for the entire operation.
    public static async Task<bool> CheckScopeAsync(IEnumerable<string> values,
        Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task> checkPage,
        Action<DirectoryAccessObservation> report,CancellationToken cancellationToken=default)
    {
        if(cancellationToken.IsCancellationRequested)return false;
        var targets=values.Take(DirectoryInventoryPolicy.MaxRosterComputers+1).ToArray();
        if(targets.Length>DirectoryInventoryPolicy.MaxRosterComputers||
            targets.Any(t=>!DirectoryInventoryPolicy.ValidFqdn(t))||
            targets.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=targets.Length)
            throw new ArgumentException("Scope checks require a bounded roster of unique computer FQDNs.");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int authenticationStopped=0;
        try
        {
            foreach(var batch in targets.Chunk(DirectoryInventoryPolicy.RosterViewPageSize))
            {
                if(stop.IsCancellationRequested)break;
                await checkPage(batch,observation=>{
                    if(observation.State=="Authentication issue"||
                        observation.Diagnostic?.HResult is int code&&unchecked((uint)code) is (0x8007052E or 0x8009030C))
                    {
                        Interlocked.Exchange(ref authenticationStopped,1);
                        stop.Cancel();
                    }
                    report(observation);
                },stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        return Volatile.Read(ref authenticationStopped)!=0;
    }

    // At most one visible page, and seven workers. A cancellation stops
    // queued targets; synchronous WMI calls must finish. Results are advisory.
    public static async Task CheckPageAsync(IEnumerable<string> values,Func<string,DirectoryAccessObservation> probe,
        Action<DirectoryAccessObservation> report,CancellationToken cancellationToken=default)
    {
        var targets=values.Take(DirectoryInventoryPolicy.RosterViewPageSize+1).ToArray();
        if(targets.Length>DirectoryInventoryPolicy.RosterViewPageSize||targets.Any(t=>!DirectoryInventoryPolicy.ValidFqdn(t))||
            targets.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=targets.Length)
            throw new ArgumentException("Status checks require one bounded page of unique computer FQDNs.");
        int next=-1;
        void Worker()
        {
            while(!cancellationToken.IsCancellationRequested)
            {
                int index=Interlocked.Increment(ref next);
                if(index>=targets.Length||cancellationToken.IsCancellationRequested)return;
                string target=targets[index];
                DirectoryAccessObservation result;
                try
                {
                    result=probe(target);
                    if(result is null||!target.Equals(result.Target,StringComparison.OrdinalIgnoreCase)||
                        result.State is not ("Online" or "No access" or "No response" or "WMI unavailable" or "Authentication issue" or "Identity mismatch" or "Not Lenovo" or "Not eligible" or "Unknown"))
                        result=new(target,"Unknown","Invalid or mismatched status observation.",DateTimeOffset.UtcNow);
                }
                catch(Exception){result=new(target,"Unknown","Status query failed.",DateTimeOffset.UtcNow);}
                try{report(result);}catch{}
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(MaxParallelism,targets.Length)).Select(_=>Task.Run(Worker))).ConfigureAwait(false);
    }
}
