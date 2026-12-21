namespace LenovoBiosManager.Core;

// The SCM host and its local check use this same narrow request. It cannot
// create jobs, expand a scope, discover arbitrary pending jobs or retry a run.
public sealed record EnterpriseInventoryWorkerRequest(Guid JobId,string Controller,int Parallelism)
{
    public void Validate()
    {
        if(JobId==Guid.Empty||
            !(string.Equals(Controller,"auto",StringComparison.OrdinalIgnoreCase)||DirectoryInventoryPolicy.ValidFqdn(Controller))||
            Parallelism is <1 or >RemoteBatchInventory.MaxParallelism)
            throw new ArgumentException("An explicit job GUID, auto or DC FQDN and 1-8 workers are required.");
    }
}

public static class EnterpriseInventoryWorker
{
    public static EnterpriseInventoryJob Check(EnterpriseInventoryStore store,EnterpriseInventoryWorkerRequest request,string ownerKey)
    {
        request.Validate();
        var job=store.Get(request.JobId);
        if(!job.OwnerKey.Equals(ownerKey,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The saved job belongs to a different operator.");
        if(!string.Equals(request.Controller,"auto",StringComparison.OrdinalIgnoreCase)&&
            !DirectoryInventoryPolicy.InDomain(request.Controller,job.Domain))
            throw new InvalidOperationException("The explicit controller must be in the original job domain.");
        return job;
    }

    // The real adapter still does full authenticated roster validation and
    // enforces object GUIDs, writer exclusion, checkpointing and auth-stop.
    public static async Task<EnterpriseInventoryProgress> RunOnceAsync(EnterpriseInventoryStore store,
        EnterpriseInventoryWorkerRequest request,string ownerKey,
        Func<Guid,string,int,CancellationToken,Task<EnterpriseInventoryProgress>> run,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var job=Check(store,request,ownerKey);
        cancellation.ThrowIfCancellationRequested();
        if(job.Pending==0)return new(job,"Already finished; no network reads requested.");
        return await run(job.Id,request.Controller,request.Parallelism,cancellation).ConfigureAwait(false);
    }
}
