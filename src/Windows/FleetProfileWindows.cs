using System.Management;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class RemoteBiosInventory
{
    // Fixed read-only CIM queries. For local deployment this uses the local
    // namespace, never remote credentials or a fallback remote endpoint.
    internal static (string Target,string DeviceHash) DeploymentIdentity(ManagementScope cim,string? expected=null)
    {
        var host=Read(cim,"SELECT Manufacturer,DNSHostName,Domain,PartOfDomain FROM Win32_ComputerSystem",1,
            x=>(Manufacturer:Text(x,"Manufacturer"),Host:Text(x,"DNSHostName"),Domain:Text(x,"Domain"),
                Joined:Text(x,"PartOfDomain").Equals("True",StringComparison.OrdinalIgnoreCase))).Single();
        string target=DirectoryInventoryPolicy.ValidLabel(host.Host)?host.Host+"."+host.Domain:host.Host;
        if(!host.Manufacturer.Trim().Equals("LENOVO",StringComparison.OrdinalIgnoreCase)||
            !DirectoryInventoryPolicy.IdentityMatches(target,host.Host,host.Domain,host.Joined)||
            (expected is not null&&!target.Equals(expected,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Domain Lenovo identity mismatch.");
        string uuid=Read(cim,"SELECT UUID FROM Win32_ComputerSystemProduct",1,x=>Text(x,"UUID")).Single();
        string hash=FirmwareVerification.DeviceFingerprint(uuid)??throw new InvalidDataException("SMBIOS UUID unavailable.");
        return(target.ToLowerInvariant(),hash);
    }

    public static FleetProfileTarget PlanProfile(string target,SmartProfile profile)=>PlanProfile(target,profile,false);

    public static FleetProfileTarget PlanProfile(string target,SmartProfile profile,bool withSvp)=>
        PlanProfile(target,profile,withSvp?FleetProfileAuthorization.ExistingSvp:FleetProfileAuthorization.PasswordFree);

    public static FleetProfileTarget PlanProfile(string target,SmartProfile profile,FleetProfileAuthorization authorization)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target))return new(target,"Blocked","Explicit target FQDN required.");
        try
        {
            var initial=Scan(target);
            if(initial.Status!="Complete"||initial.Inventory is null)
                return new(target,"Blocked",initial.Status+": Complete Lenovo inventory required.");
            var cim=Scope(target,@"root\cimv2");
            var identity=DeploymentIdentity(cim,target);
            ManagementScope? wmi=null;
            string[] Selections(string name)
            {
                if(!Policy.IsPilotSetting(name)||!Policy.IsSafeToken(name))return [];
                wmi??=Scope(target,@"root\wmi");
                // This is the only remote method invoked; it reads choices.
                return Read(wmi,"SELECT * FROM Lenovo_GetBiosSelections",1,row=>{
                    if(row is not ManagementObject instance)throw new InvalidDataException("Unexpected WMI instance.");
                    using var input=instance.GetMethodParameters("GetBiosSelections");
                    if(input is null)throw new InvalidDataException("Missing selection method schema.");
                    var properties=input.Properties.Cast<PropertyData>().ToArray();
                    if(properties.Length!=1||!properties[0].Name.Equals("Item",StringComparison.OrdinalIgnoreCase)||
                        properties[0].Type!=CimType.String||properties[0].IsArray)
                        throw new InvalidDataException("Unexpected selection method schema.");
                    input[properties[0].Name]=name;
                    using var output=instance.InvokeMethod("GetBiosSelections",input,
                        new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                    if(output is null)return Array.Empty<string>();
                    string status=Text(output,"return");
                    if(status.Length==0)status=Text(output,"ReturnValue");
                    if(!Policy.Success(status))return Array.Empty<string>();
                    object? raw=output.Properties.Cast<PropertyData>().SingleOrDefault(x=>
                        x.Name.Equals("Selections",StringComparison.OrdinalIgnoreCase))?.Value;
                    string[] values=raw switch{string s when s.Length<=16384=>s.Split(','),string[] a when a.Length<=512=>a,_=>[]};
                    return values.Where(v=>v is {Length:>0 and <=256}&&Policy.IsSafeToken(v))
                        .Distinct(StringComparer.Ordinal).ToArray();
                }).Single();
            }
            var plan=FleetProfileDeployment.Prepare(target,identity.DeviceHash,profile,initial.Inventory,Selections,authorization);
            if(plan.Status=="Blocked")return plan;
            var fresh=Scan(target);
            if(fresh.Status!="Complete"||fresh.Inventory is null||
                !FleetProfileDeployment.SameInventory(initial.Inventory,fresh.Inventory)||
                identity!=DeploymentIdentity(cim,target))
                return new(target,"Blocked","Inventory or identity changed during planning.");
            return plan;
        }
        catch(Exception ex){return new(target,"Blocked","Remote plan unavailable ("+ex.GetType().Name+").");}
    }
}

public sealed record FleetLocalApplyReport(string Status,string Message,int ExitCode,string? Target=null,
    string? Journal=null,ProfileApplyResult? Result=null);

public static class FleetProfileLocalDeployment
{
    // Broad GPO/startup distribution can safely skip domain Lenovo devices
    // outside the reviewed manifest. This never supplies or guesses an SVP.
    public static FleetLocalApplyReport Dispatch(string manifestPath,string approvedHash,string journalParent,bool apply)
    {
        string? target=null;
        try
        {
            if(!WmiProvider.IsAdministrator())
                return new("Blocked","Already elevated administrator or SYSTEM required; no elevation prompt.",2);
            FleetProfileManifest manifest;
            using(var input=File.OpenRead(manifestPath))
                manifest=FleetProfileDeployment.LoadApproved(input,approvedHash);
            var local=RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"));
            target=local.Target;
            var route=FleetProfileDeployment.Dispatch(manifest,target,local.DeviceHash,DateTimeOffset.UtcNow);
            if(!apply||route.Status!="EligibleForLocalValidation")
                return new(route.Status,route.Message,route.ExitCode,target);
            // The existing service reopens the manifest with the same pin,
            // rechecks identity, writes intent/backup, and performs guarded Save.
            return Apply(manifestPath,approvedHash,journalParent);
        }
        catch(Exception ex)
        {
            return new("Blocked",ex.GetType().Name+": Dispatch prerequisites unavailable. No firmware write started by routing.",2,target);
        }
    }

    public static FleetLocalApplyReport Apply(string manifestPath,string approvedHash,string journalParent,TextReader? secretInput=null)
    {
        string? target=null,journal=null;bool intent=false;
        FleetLocalApplyReport Block(string message)=>new("Blocked",message,2,target,journal);
        try
        {
            if(!WmiProvider.IsAdministrator())return Block("Already elevated administrator or SYSTEM required; no elevation prompt.");
            using var input=File.OpenRead(manifestPath);
            var manifest=FleetProfileDeployment.LoadApproved(input,approvedHash);
            var local=RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"));
            target=local.Target;
            var row=FleetProfileDeployment.Select(manifest,target,local.DeviceHash,DateTimeOffset.UtcNow);
            bool protectedPlan=row.Plan?.AuthorizationMode=="ExistingSVP";
            if(protectedPlan!=(secretInput is not null))
                return Block("Explicit --stdin is required only for an ExistingSVP plan.");
            var provider=new WmiProvider();
            var current=provider.Scan();
            var check=FleetProfileDeployment.Prepare(target,local.DeviceHash,manifest.Profile,current,provider.Selections,protectedPlan);
            if(check.Plan is null||check.Status!=row.Status||!FleetProfileDeployment.SameAuthorization(row,check)||
                !ProfileApplyPolicy.SamePlan(row.Plan!,check.Plan))
                return Block("Local plan differs from the approved plan; prepare a new manifest.");
            if(row.Status=="AlreadyMatched")return new("AlreadyMatched","All selected values already match. No write attempted.",0,target);
            string parent=Path.GetFullPath(journalParent);
            string root=Path.GetPathRoot(parent)??"";
            if(root.Length!=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\')
                return Block("Trusted local drive required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                return Block("Trusted fixed NTFS journal parent required.");
            BootPathTrust.RequireTrusted(parent);
            string attempt=Path.Combine(parent,"FleetProfile-"+approvedHash.ToUpperInvariant());
            Directory.CreateDirectory(attempt);
            BootPathTrust.RequireTrusted(attempt);
            journal=Path.Combine(attempt,"Attempt.json");
            if(RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"))!=local)
                return Block("Local identity changed before application.");
            string? secret=null;
            if(protectedPlan)
            {
                try{secret=FleetProfileDeployment.ReadSvp(secretInput!,AuthenticatedSettings.Inspect(current));}
                catch(Exception){return Block("Invalid or unavailable SVP input. No firmware operation started.");}
            }
            // No password is included in the intent, plan or outcome.
            if(RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"))!=local||
                manifest.CreatedUtc<DateTimeOffset.UtcNow.AddHours(-24))
                return Block("Identity changed or manifest expired before application.");
            using(var stream=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,Target=target,
                    ManifestSha256=approvedHash,DeviceHash=local.DeviceHash,Approved=row,
                    Note="Local deployment intent. Not proof of successful write."},Codec.Json);
                stream.Flush(true);
            }
            intent=true;
            // Existing guarded local service performs a new scan, exact plan
            // comparison, backup, final validation, stage and single Save.
            ProfileApplyResult result;
            try
            {
                result=protectedPlan?
                    AuthenticatedSettingManager.ApplyProfile(manifest.Profile,row.Plan!,current,secret!,attempt):
                    new ProfileApplyService(provider).Apply(manifest.Profile,row.Plan!,attempt);
            }
            finally{secret=null;}
            int code=result.Status=="AlreadyMatched"?0:result.Status=="SavedPendingReboot"?3010:result.Status=="Blocked"?2:3;
            var report=new FleetLocalApplyReport(result.Status,result.Message,code,target,journal,result);
            using(var output=new FileStream(Path.Combine(attempt,"Outcome.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(output,report,Codec.Json);output.Flush(true);}
            return report;
        }
        catch(Exception ex){return new(intent?"ReviewRequired":"Blocked",
            ex.GetType().Name+": "+(intent?"Inspect the local attempt and BIOS before any retry.":"Validation failed or attempt already exists; no write started."),
            intent?3:2,target,journal);}
    }
}
