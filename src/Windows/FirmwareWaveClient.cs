using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareWaveClientReport(string Status,string Message,int ExitCode,string? Target=null,
    int? Wave=null,string? JobSha256=null,FirmwareCacheResult? Stage=null,FirmwareClientReadinessReport? Readiness=null)
{
    public string Scope=>"Package staging and local diagnostics only. No extraction, execution, or reboot.";
}

public static class FirmwareWaveClient
{
    public static async Task<FirmwareWaveClientReport> RunAsync(string jobPath,string approvedSha256,string localCache,
        CancellationToken token=default)
    {
        string? target=null;FirmwareWaveJob? job=null;
        FirmwareCacheResult? stage=null;FirmwareClientReadinessReport? readiness=null;
        FirmwareWaveClientReport Result(string status,string message,int code)=>
            new(status,message,code,target,job?.Wave,approvedSha256,stage,readiness);
        try
        {
            token.ThrowIfCancellationRequested();
            job=FirmwareWaveJobs.Load(jobPath,approvedSha256,DateTimeOffset.UtcNow);
            var local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
            var selection=FirmwareWaveJobs.Select(job,local,DateTimeOffset.UtcNow);
            if(selection.Status=="NotTargeted")return Result(selection.Status,selection.Message,0);
            if(selection.Status!="SelectedForStaging")return Result("Blocked",selection.Message,2);
            token.ThrowIfCancellationRequested();
            var queue=job.Queue;var package=queue.Package;
            // Use the reviewed candidate as a preview; the current catalog must
            // still match its full metadata, not only ID and digest.
            stage=await FirmwarePackageCache.PrepareAsync(queue.MachineType,queue.WindowsVersion,
                package.Candidate.Id,package.Sha256,package.CertificateSha256,localCache,token:token,
                preview:package.Candidate,shareRoot:job.ShareRoot).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(stage.Status is not ("StagedForReview" or "ReusedForReview")||
                !FirmwareCachePolicy.Matches(stage.Entry,package))
                return Result("Blocked","Staging did not establish the exact reviewed package.",2);
            readiness=await FirmwareClientInspection.InspectAsync(queue.MachineType,queue.WindowsVersion,
                package.Candidate.Id,package.Sha256,package.CertificateSha256,localCache,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var fresh=RemoteBiosInventory.ReadLocalFirmwareDevice();
            if(!string.Equals(target,fresh.Target,StringComparison.OrdinalIgnoreCase)||
                FirmwareWaveJobs.Select(job,fresh,DateTimeOffset.UtcNow).Status!="SelectedForStaging")
                return Result("Blocked","Local identity or source BIOS changed during preparation; review again.",2);
            if(!FirmwareCachePolicy.Matches(readiness.Cache?.Entry,package))
                return Result("Blocked","The verified package metadata changed during preparation.",2);
            return readiness.Decision.Status switch
            {
                "CandidateForReview"=>Result("PreparedForReview","Exact package staged; preliminary readiness observed. No installer launched.",0),
                "Cancelled"=>Result("Cancelled","Staging or readiness cancelled.",130),
                "ManualReview" or "NotCandidate"=>Result("ManualReview",readiness.Decision.Message,3),
                _=>Result("Blocked",readiness.Decision.Message,2)
            };
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested)
        {return Result("Cancelled","Staging or readiness cancelled.",130);}
        catch(Exception ex)
        {return Result("Blocked","Staging job unavailable ("+ex.GetType().Name+"). No installer launched.",2);}
    }
}
