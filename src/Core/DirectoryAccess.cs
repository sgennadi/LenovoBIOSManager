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
    public static string ClassifyFailure(int hresult,bool identityVerified,bool rpcReachable=false)=>unchecked((uint)hresult) switch
    {
        0x80070005 or 0x80041003 or 0x80041062 or 0x8007052E or 0x8009030C=>"No access",
        0x800706BA or 0x800706BE or 0x800705B4=>identityVerified||rpcReachable?"WMI unavailable":"No response",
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
        return string.IsNullOrWhiteSpace(query)||new[]{item.Name,item.DnsHostName,item.OperatingSystem,item.DistinguishedName}
            .Any(value=>value.Contains(query.Trim(),StringComparison.OrdinalIgnoreCase));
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
                        result.State is not ("Online" or "No access" or "No response" or "DNS unavailable" or "RPC unavailable" or "WMI unavailable" or "Authentication issue" or "Identity mismatch" or "Not Lenovo" or "Not eligible" or "Unknown"))
                        result=new(target,"Unknown","Invalid or mismatched status observation.",DateTimeOffset.UtcNow);
                }
                catch(OperationCanceledException)when(cancellationToken.IsCancellationRequested){return;}
                catch(Exception){result=new(target,"Unknown","Status query failed.",DateTimeOffset.UtcNow);}
                try{report(result);}catch{}
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(MaxParallelism,targets.Length)).Select(_=>Task.Run(Worker))).ConfigureAwait(false);
    }
}
