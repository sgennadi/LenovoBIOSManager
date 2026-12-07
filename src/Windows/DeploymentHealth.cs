using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class DeploymentHealth
{
    public static async Task<DeploymentHealthReport> InspectAsync(string planPath,string planHash,string cliHash,
        IProgress<string>? progress=null,CancellationToken token=default)
    {
        var started=DateTimeOffset.UtcNow;
        var checks=new List<DeploymentHealthItem>();string? target=null;
        using var identity=WindowsIdentity.GetCurrent();
        bool system=identity.IsSystem;
        DeploymentHealthReport Result(bool complete,bool cancelled=false,bool excluded=false)=>
            new(started,DateTimeOffset.UtcNow,target,system?"LocalSystem":"Current Windows identity",checks.ToArray(),complete,cancelled,excluded);
        async Task<bool> Step(string name,string advice,Func<Task<(string Status,string Detail)>> read)
        {
            token.ThrowIfCancellationRequested();progress?.Report(name);
            try
            {
                var r=await read().ConfigureAwait(false);token.ThrowIfCancellationRequested();
                checks.Add(new(name,r.Status,r.Detail,advice));return r.Status=="Pass";
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(Exception ex){checks.Add(new(name,"Error",ex.GetType().Name+": "+ex.Message,advice));return false;}
        }
        Task<bool> Sync(string name,string advice,Func<(string,string)> read)=>Step(name,advice,()=>Task.FromResult(read()));
        FirmwareReportingPlan? plan=null;FirmwareClientSetupSpec? spec=null;
        FirmwareWaveJob? job=null;FleetFirmwareDevice? local=null;FirmwareQueueTarget? selected=null;
        try
        {
            if(!await Sync("Reporting plan","Use the reviewed, unexpired plan and trusted CLI digest.",()=>{
                if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Elevation required.");
                if(!WimReadiness.IsSha256(cliHash))throw new ArgumentException("Approved CLI SHA-256 required.");
                plan=FirmwareReportingInfrastructurePolicy.Load(planPath,planHash,DateTimeOffset.UtcNow);
                spec=FirmwareClientSetupPolicy.Rebuild(plan,DateTimeOffset.UtcNow);
                return ("Pass","Pinned plan and fixed reporting-only task validated.");
            }).ConfigureAwait(false))return Result(false);
            var p=plan!;var s=spec!;
            if(!await Sync("Pinned job","Deploy the original job to its protected local path.",()=>{
                FirmwareClientSetup.RequireLocalFile(s.JobPath);
                job=FirmwareWaveJobs.LoadForReporting(s.JobPath,p.JobSha256,DateTimeOffset.UtcNow);
                return ("Pass","Original local job digest matched.");
            }).ConfigureAwait(false))return Result(false);
            var j=job!;
            if(!await Sync("WMI / device identity","Check CIM, domain membership, Lenovo model and SMBIOS identity.",()=>{
                local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
                selected=FirmwareClientSetupPolicy.Select(p,j,local);
                return selected is null?("Review","Outside the selected reporting wave."):
                    ("Pass",$"{local.Model} | Windows {local.WindowsVersion} | BIOS {local.BiosVersion}; identity matched.");
            }).ConfigureAwait(false))return Result(false,excluded:checks[^1].Status=="Review");
            var expected=selected!;var device=local!;
            async Task<(string,string)> DnsCheck(string host)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var addresses=await Dns.GetHostAddressesAsync(host,timeout.Token).ConfigureAwait(false);
                if(addresses.Length==0)throw new InvalidDataException("No resolved addresses.");
                return ("Pass",$"{host}: {addresses.Length} address(es); DNS is not authentication.");
            }
            await Step("DNS / domain controller","Check DNS and the exact DC name.",()=>DnsCheck(p.Controller)).ConfigureAwait(false);
            await Step("DNS / report server","Check the dedicated file server FQDN.",()=>DnsCheck(FirmwareReportingInfrastructurePolicy.Server(p))).ConfigureAwait(false);
            await Sync("AD / Kerberos LDAP","Check DNS, time synchronization, Kerberos and computer SID.",()=>{
                var accounts=ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(p.Controller,p.Domain,[expected.Target]);
                if(accounts.Length!=1||accounts[0].Target!=expected.Target||accounts[0].Sid!=p.Folders.Single(f=>f.Target==expected.Target).ComputerSid)
                    throw new InvalidDataException("Reviewed computer SID differs.");
                return ("Pass","Signed/sealed Kerberos LDAP and exact enabled computer SID matched.");
            }).ConfigureAwait(false);
            await Sync("Installed CLI","Restore the approved single-file CLI in its protected directory.",()=>{
                FirmwareClientSetup.RequireLocalFile(s.Executable);
                if(new DirectoryInfo(Path.GetDirectoryName(s.Executable)!).EnumerateFileSystemInfos().Take(2).Count()!=1)
                    throw new InvalidDataException("Unexpected entries in CLI directory.");
                using var file=new FileStream(s.Executable,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(file.Length is <=0 or >1024L*1024*1024||
                    !Convert.ToHexString(SHA256.HashData(file)).Equals(cliHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("CLI digest mismatch.");
                return ("Pass","Protected local executable and SHA-256 matched.");
            }).ConfigureAwait(false);
            await Sync("NTFS / report spool","Use Client Setup for missing directories. Preserve pending reports; inspect delivery failures.",()=>{
                if(FirmwareClientSetup.NeedsDirectory(s.Spool))throw new DirectoryNotFoundException("Spool missing.");
                var entries=new DirectoryInfo(s.Spool).EnumerateFiles("Pending-*.json",SearchOption.TopDirectoryOnly)
                    .Take(FirmwareReportDelivery.MaxPending+1).ToArray();
                if(entries.Length>FirmwareReportDelivery.MaxPending)throw new InvalidDataException("Spool exceeds limit.");
                foreach(var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    BootPathTrust.RequireTrusted(s.Spool,entry.Name);
                    byte[] bytes=FirmwareReportDelivery.ReadBytes(entry.FullName);
                    if(entry.Name!=FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytes),true))
                        throw new InvalidDataException("Pending report digest mismatch.");
                    _=FirmwareReportDelivery.Decode(bytes,DateTimeOffset.UtcNow);
                }
                return entries.Length==0?("Pass","Protected spool exists; no pending reports."):
                    ("Review",$"{entries.Length} pending report(s); integrity checked, delivery not established.");
            }).ConfigureAwait(false);
            await Sync("NTFS / attempt journal","Inspect protected journal; never remove reservations to retry automatically.",()=>{
                string path=FirmwareWaveExecutionClient.RequireAttemptParent();
                if(FirmwareClientSetupPolicy.Within(s.Spool,path)||FirmwareClientSetupPolicy.Within(path,s.Spool))
                    throw new InvalidDataException("Spool and journal overlap.");
                if(FirmwareClientSetup.NeedsDirectory(path))throw new DirectoryNotFoundException("Journal missing.");
                return ("Pass","Protected journal directory verified; reservations unchanged.");
            }).ConfigureAwait(false);
            await Sync("SMB / read access","Test actual reporting under LocalSystem. Read access does not prove write rights or encryption.",()=>{
                var dir=new DirectoryInfo(FirmwareReportDelivery.DeviceFolder(p.ReportShare,expected.Target));
                var a=dir.Attributes;
                if((a&FileAttributes.Directory)==0||(a&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new InvalidDataException("Device report directory unavailable.");
                using var entries=dir.EnumerateFileSystemInfos("Report-*.json",SearchOption.TopDirectoryOnly).GetEnumerator();
                _=entries.MoveNext();
                return system?("Pass","Own folder readable as LocalSystem; no write probe."):
                    ("Review","Own folder readable as current user; LocalSystem access not established.");
            }).ConfigureAwait(false);
            int? last=null,state=null;DateTime? lastRun=null;
            bool taskOk=await Sync("Task Scheduler","Inspect the exact reporting task. Do not automatically replace it.",()=>{
                var observation=ReadTask(s);last=observation.LastResult;state=observation.State;lastRun=observation.LastRun;
                return observation.Difference is null?("Pass","Reporting action, SYSTEM principal and selected task settings matched; ACL not audited."):
                    ("Error",observation.Difference);
            }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(taskOk&&last is int code)
                checks.Add(new("Last reporting run",code==0&&state!=4&&lastRun.HasValue&&lastRun.Value.Year>=2000?"Pass":"Review",
                    $"Last task code 0x{unchecked((uint)code):X8}; state {state}; last run {lastRun}. Not firmware outcome.",
                    "Inspect Dashboard and local spool; do not retry flashing based on this result."));
            await Step("Lenovo catalog","Check HTTPS/proxy access and review any changed package metadata.",async()=>{
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var catalog=await FirmwareUpdates.CheckAsync(device.MachineType,device.WindowsVersion,device.BiosVersion,timeout.Token).ConfigureAwait(false);
                if(catalog.Status!="ReviewCandidates"||catalog.Warnings.Length!=0)
                    return ("Error","Catalog "+catalog.Status+"; warnings "+catalog.Warnings.Length+".");
                var candidate=FirmwareDownloadPolicy.Select(catalog,j.Queue.Package.Candidate.Id);
                return FirmwareCachePolicy.SamePackage(candidate,j.Queue.Package.Candidate)?
                    ("Pass","Reviewed package metadata matched; no package download or signature check."):
                    ("Error","Reviewed package metadata changed.");
            }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Result(true);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){return Result(false,true);}
        catch(Exception ex){checks.Add(new("Health check","Error",ex.GetType().Name+": "+ex.Message,"Inspect local diagnostics."));return Result(false);}
    }

    private sealed record TaskObservation(string? Difference,int LastResult,int State,DateTime LastRun);
    private static TaskObservation ReadTask(FirmwareClientSetupSpec spec)
    {
        object? service=null,folder=null,task=null,definition=null,principal=null;
        try
        {
            service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",throwOnError:true)!)
                ??throw new InvalidOperationException("Task Scheduler unavailable.");
            dynamic scheduler=service;scheduler.Connect();folder=scheduler.GetFolder(@"\");
            dynamic root=folder;task=root.GetTask(spec.TaskName);dynamic actual=task;
            int code=unchecked((int)Convert.ToInt64(actual.LastTaskResult));int state=Convert.ToInt32(actual.State);
            DateTime run=Convert.ToDateTime(actual.LastRunTime);
            if((string)actual.Path!="\\"+spec.TaskName||!(bool)actual.Enabled)
                return new("Task path or enabled state differs.",code,state,run);
            definition=actual.Definition;dynamic def=definition;principal=def.Principal;dynamic user=principal;
            string id=(string)user.UserId;
            var sid=id.StartsWith("S-",StringComparison.OrdinalIgnoreCase)?new SecurityIdentifier(id):
                (SecurityIdentifier)new NTAccount(id).Translate(typeof(SecurityIdentifier));
            if(!sid.IsWellKnown(WellKnownSidType.LocalSystemSid)||Convert.ToInt32(user.LogonType)!=5||Convert.ToInt32(user.RunLevel)!=1)
                return new("Unexpected task principal or logon type.",code,state,run);
            return new(DeploymentHealthPolicy.TaskDifference(spec,(string)actual.Xml),code,state,run);
        }
        finally
        {
            foreach(var item in new[]{principal,definition,task,folder,service})
                if(item is not null&&Marshal.IsComObject(item))
                    try{Marshal.ReleaseComObject(item);}catch(InvalidComObjectException){}
        }
    }
}
