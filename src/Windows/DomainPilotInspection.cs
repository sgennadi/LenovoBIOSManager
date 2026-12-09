using System.Management;
using System.Security.Principal;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class DomainPilotInspection
{
    public static DomainPilotReport Inspect(string planPath,string planHash,string version)
    {
        using var identity=WindowsIdentity.GetCurrent();
        var now=DateTimeOffset.UtcNow;
        return DomainPilotEvidence.Collect(version,now,identity.IsSystem,
            ()=>FirmwareReportingInfrastructurePolicy.Load(planPath,planHash,now),ReadLocalIdentity,
            (controller,domain,target)=>ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(controller,domain,[target]),
            ReadOwnFolder);
    }

    private static DomainPilotIdentity ReadLocalIdentity()
    {
        using var searcher=new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT DNSHostName,Domain,PartOfDomain FROM Win32_ComputerSystem"),
            new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(25),ReturnImmediately=true,Rewindable=false});
        using var rows=searcher.Get();
        DomainPilotIdentity? found=null;
        foreach(ManagementObject row in rows)
        {
            using(row)
            {
                if(found is not null||row["PartOfDomain"] is not bool joined)
                    throw new InvalidDataException("Local domain identity unavailable or ambiguous.");
                found=new(joined,row["DNSHostName"] as string??"",row["Domain"] as string??"");
            }
        }
        return found??throw new InvalidDataException("Local domain identity unavailable.");
    }

    private static void ReadOwnFolder(string path)
    {
        var dir=new DirectoryInfo(path);
        var attributes=dir.Attributes;
        if((attributes&FileAttributes.Directory)==0||
            (attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Own report directory unavailable.");
        // Enumerate only the reviewed own directory; do not read report content,
        // enumerate siblings, create files or change credentials/connections.
        using var rows=dir.EnumerateFileSystemInfos("Report-*.json",SearchOption.TopDirectoryOnly).GetEnumerator();
        _=rows.MoveNext();
    }
}
