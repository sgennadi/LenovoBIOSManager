using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareWaveResultReport(string Status,string Message,int ExitCode,DateTimeOffset CapturedUtc,
    string? Target=null,int? Wave=null,string? JobSha256=null,string? PackageSha256=null,string? ManifestSha256=null,
    FirmwareVerificationReport? Verification=null)
{
    public string Scope=>"Read-only local wave result; an observed BIOS version does not prove package causality.";
}

public static class FirmwareWaveResultClient
{
    public static FirmwareWaveResultReport Read(string jobHash,string packageHash,string manifestHash)
    {
        string? target=null;FirmwareWaveAttempt? attempt=null;
        FirmwareWaveResultReport Result(string status,string message,int code,FirmwareVerificationReport? verification=null)=>
            new(status,message,code,DateTimeOffset.UtcNow,target,attempt?.Wave,jobHash,packageHash,manifestHash,verification);
        try
        {
            if(!WmiProvider.IsAdministrator())
                return Result("Blocked","Already elevated administrator or SYSTEM required.",2);
            if(!WimReadiness.IsSha256(jobHash)||!WimReadiness.IsSha256(packageHash)||!WimReadiness.IsSha256(manifestHash))
                return Result("Blocked","Independently reviewed job, package and manifest SHA-256 pins required.",2);
            var local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
            if(local.Status!="Complete"||!FirmwareVerification.ValidObservation(local.Boot))
                return Result("Blocked","Verified local domain Lenovo identity required.",2);
            string parent=FirmwareWaveExecutionClient.RequireAttemptParent();
            string name=FirmwareWaveExecution.AttemptName(local.Boot!.DeviceHash,packageHash);
            string path=Path.Combine(parent,name);
            try{_ = File.GetAttributes(path);}
            catch(FileNotFoundException){return Result("NoAttempt","No recorded attempt for this device and package. No success or retry conclusion.",3);}
            BootPathTrust.RequireTrusted(parent,name);
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length is <=0 or >1048576)
                return Result("ReviewRequired","Incomplete or invalid reservation. Do not retry automatically.",3);
            attempt=JsonSerializer.Deserialize<FirmwareWaveAttempt>(input,Codec.Json);
            var reason=FirmwareWaveResultPolicy.ReservationBlockReason(attempt,local,jobHash,packageHash,manifestHash,DateTimeOffset.UtcNow);
            if(reason is not null)return Result("ReviewRequired",reason,3);
            string? Guard(FirmwareSilentPlan plan,FirmwareVerificationIntent intent,FirmwareBootObservation current)
            {
                var fresh=RemoteBiosInventory.ReadLocalFirmwareDevice();
                string? block=FirmwareWaveResultPolicy.ReservationBlockReason(attempt,fresh,jobHash,packageHash,manifestHash,DateTimeOffset.UtcNow);
                if(block is not null)return block;
                if(fresh.Boot!.LastBootUtc!=current.LastBootUtc||fresh.BiosVersion!=current.BiosVersion)
                    return "Local BIOS or boot observation changed during collection.";
                return FirmwareWaveResultPolicy.LaunchBlockReason(attempt!,plan,intent,current);
            }
            var verification=FirmwareSilentInstaller.VerifyGuarded(attempt!.PackageFolder,manifestHash,Guard);
            return Result(verification.Status=="Blocked"?"ReviewRequired":verification.Status,
                verification.Message,verification.Status=="Blocked"?3:verification.ExitCode,verification);
        }
        catch(Exception ex)
        {
            return Result("ReviewRequired","Result unavailable ("+ex.GetType().Name+"). Inspect the protected journals; never retry automatically.",3);
        }
    }
}
