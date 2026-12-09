namespace LenovoBiosManager.Core;

public sealed record DomainPilotIdentity(bool DomainJoined,string Host,string Domain);

public sealed record DomainPilotReport(int SchemaVersion,string ApplicationVersion,DateTimeOffset CapturedUtc,
    string IdentityContext,string Status,string Plan,string LocalIdentity,string Directory,string SmbRead)
{
    public string SmbAuthentication => "NotVerified";
    public string SmbEncryption => "NotVerified";
    public string SmbWriteAndIsolation => "NotTested";
    public string Scope => "Read-only reporting-plan and domain observations; no firmware, task, AD or SMB writes. Server-side authentication/encryption and pilot acceptance require separate evidence.";
    public int ExitCode => Status=="Observed"?0:Status is "Blocked" or "NotTargeted"?2:3;
}

public static class DomainPilotEvidence
{
    // Separate from deployment-health: requires no installed job, CLI staging,
    // firmware identity, task registration, firmware catalog, or execution.
    public static DomainPilotReport Collect(string version,DateTimeOffset now,bool system,
        Func<FirmwareReportingPlan> loadPlan,Func<DomainPilotIdentity> readIdentity,
        Func<string,string,string,FirmwareReportingAccount[]> resolveAccount,Action<string> readOwnFolder)
    {
        if(!ApplicationUpdates.ValidVersion(version))throw new ArgumentException("Invalid application version.");
        string planState="NotTested",local="NotTested",directory="NotTested",smb="NotTested";
        DomainPilotReport Result(string status)=>new(1,version,now,system?"LocalSystem":"CurrentWindowsIdentity",
            status,planState,local,directory,smb);
        FirmwareReportingPlan plan;
        try
        {
            plan=loadPlan();
            FirmwareReportingInfrastructurePolicy.Validate(plan,now);
            planState="Validated";
        }
        catch(Exception)
        {
            planState="Rejected";
            return Result("Blocked");
        }
        DomainPilotIdentity identity;
        try{identity=readIdentity();}
        catch(Exception){local="Unavailable";return Result("ReviewRequired");}
        if(!identity.DomainJoined)
        {
            local="NotDomainJoined";
            return Result("NotTargeted");
        }
        if(!DirectoryInventoryPolicy.ValidFqdn(identity.Domain))
        {
            local="Unavailable";
            return Result("ReviewRequired");
        }
        if(!identity.Domain.Equals(plan.Domain,StringComparison.OrdinalIgnoreCase))
        {
            local="DomainMismatch";
            return Result("Blocked");
        }
        string target=DirectoryInventoryPolicy.ValidLabel(identity.Host)?
            identity.Host+"."+identity.Domain:identity.Host;
        if(!DirectoryInventoryPolicy.IdentityMatches(target,identity.Host,identity.Domain,true))
        {
            local="Unavailable";
            return Result("ReviewRequired");
        }
        var folder=plan.Folders.SingleOrDefault(f=>f.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(folder is null){local="NotInRoster";return Result("NotTargeted");}
        local="MatchedRoster";
        try
        {
            var accounts=resolveAccount(plan.Controller,plan.Domain,folder.Target);
            if(accounts.Length!=1||accounts[0] is null||
                !accounts[0].Target.Equals(folder.Target,StringComparison.OrdinalIgnoreCase)||
                accounts[0].Sid!=folder.ComputerSid)
            {
                directory="AccountMismatch";
                return Result("Blocked");
            }
            directory="AccountMatched";
        }
        catch(Exception){directory="Unavailable";return Result("ReviewRequired");}
        // A user-mode SMB read is not useful evidence for the SYSTEM reporting task.
        if(!system){smb="RequiresLocalSystem";return Result("ReviewRequired");}
        try{readOwnFolder(folder.UncPath);smb="OwnFolderReadable";}
        catch(Exception){smb="Unavailable";return Result("ReviewRequired");}
        return Result("Observed");
    }
}
