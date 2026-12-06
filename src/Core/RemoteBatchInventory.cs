namespace LenovoBiosManager.Core;

public sealed record RemoteBatchUpdate(int Index,int Completed,int Total,RemoteInventoryReport Result);
public sealed record RemoteBatchReport(string Status,string Message,DateTimeOffset StartedUtc,
    DateTimeOffset FinishedUtc,int Parallelism,RemoteInventoryReport[] Results)
{
    public int Total=>Results.Length;
    public int CompleteCount=>Results.Count(r=>r.Status=="Complete");
    public int NonLenovoCount=>Results.Count(r=>r.Status=="NotLenovo");
    public int NotStartedCount=>Results.Count(r=>r.Status=="NotStarted");
    public int IncompleteCount=>Total-CompleteCount-NonLenovoCount-NotStartedCount;
    public int ExitCode=>Status=="Complete"?0:Status=="Cancelled"?130:3;
}

public static class RemoteBatchInventory
{
    public const int MaxTargets=200,DefaultParallelism=4,MaxParallelism=8;

    public static string[] Targets(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var input=values.Take(MaxTargets+1).ToArray();
        if(input.Length is <1 or >MaxTargets||input.Any(v=>!DirectoryInventoryPolicy.ValidFqdn(v)))
            throw new ArgumentException("Provide 1-200 explicit domain computer FQDNs; no IPs, ranges or wildcard targets.");
        return input.Select(v=>v.ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static async Task<RemoteBatchReport> RunAsync(IEnumerable<string> values,int parallelism,
        Func<string,RemoteInventoryReport> scan,IProgress<RemoteBatchUpdate>? progress=null,
        CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        string[] targets=Targets(values);
        if(parallelism<1||parallelism>MaxParallelism)
            throw new ArgumentOutOfRangeException(nameof(parallelism),"Parallelism must be 1-8.");
        var started=DateTimeOffset.UtcNow;
        var results=new RemoteInventoryReport?[targets.Length];
        var gate=new object();
        int next=0,completed=0;

        void Worker()
        {
            while(true)
            {
                int index;
                lock(gate)
                {
                    if(cancellationToken.IsCancellationRequested||next>=targets.Length)return;
                    index=next++;
                }
                string target=targets[index];
                RemoteInventoryReport result;
                try
                {
                    result=scan(target);
                    if(result is null||!target.Equals(result.Target,StringComparison.OrdinalIgnoreCase)||
                        result.Status is not ("Complete" or "Partial" or "NotLenovo" or "IdentityMismatch" or "Unavailable" or "Blocked"))
                        result=new("Unavailable","Scanner returned an invalid or mismatched result.",target);
                }
                catch(Exception ex){result=new("Unavailable","Inventory query failed ("+ex.GetType().Name+").",target);}
                lock(gate)
                {
                    results[index]=result;
                    completed++;
                    // Progress is advisory; a reporting failure must not
                    // interrupt other inventory reads or lose the result.
                    try{progress?.Report(new(index,completed,targets.Length,result));}catch{}
                }
            }
        }
        // Synchronous WMI calls run on a bounded number of worker threads.
        // Do not pass cancellation into Task.Run: collect completed results
        // even if cancellation is requested before the first worker starts.
        var workers=Enumerable.Range(0,Math.Min(parallelism,targets.Length))
            .Select(_=>Task.Run(Worker)).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
        var final=targets.Select((t,i)=>results[i]??new RemoteInventoryReport(
            "NotStarted","Cancelled before this target was claimed; no query attempted.",t)).ToArray();
        bool cancelled=final.Any(r=>r.Status=="NotStarted");
        bool complete=final.All(r=>r.Status is "Complete" or "NotLenovo");
        return new(cancelled?"Cancelled":complete?"Complete":"Partial",
            cancelled?"Queued targets cancelled; in-flight reads have returned.":complete?
                "All selected targets evaluated. Non-Lenovo devices are not applicable.":
                "Some selected targets could not be fully inventoried. Inspect individual reports.",
            started,DateTimeOffset.UtcNow,parallelism,final);
    }
}
