using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareClientReadinessReport(DateTimeOffset CapturedUtc,string Computer,string MachineType,
    string WindowsVersion,string PackageId,FirmwareClientDecision Decision,FirmwareCacheResult? Cache,
    FirmwareReadinessReport? Diagnostics)
{
    public string Scope=>"Read-only local observations, not flash eligibility or authorization. Revalidate before any installation.";
    public int ExitCode=>Decision.ExitCode;
}

public static class FirmwareClientInspection
{
    public static async Task<FirmwareClientReadinessReport> InspectAsync(string machineType,string windowsVersion,
        string packageId,string sha256,string certificateSha256,string cacheDirectory,CancellationToken token=default)
    {
        FirmwareCacheResult? cache=null;
        FirmwareReadinessReport? diagnostics=null;
        FirmwareClientDecision decision;
        try
        {
            token.ThrowIfCancellationRequested();
            cache=await FirmwarePackageCache.InspectLocalAsync(machineType,windowsVersion,packageId,sha256,
                certificateSha256,cacheDirectory,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            diagnostics=FirmwarePreflight.Inspect();
            token.ThrowIfCancellationRequested();
            decision=FirmwareClientReadiness.Evaluate(cache.Status,cache.Comparison,diagnostics);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested)
        {
            decision=new("Cancelled","Read-only verification cancelled.",130);
        }
        catch(Exception ex)
        {
            decision=new("Blocked","Local diagnostics unavailable ("+ex.GetType().Name+").",2);
        }
        return new(DateTimeOffset.UtcNow,Environment.MachineName,machineType,windowsVersion,packageId,decision,cache,diagnostics);
    }
}
