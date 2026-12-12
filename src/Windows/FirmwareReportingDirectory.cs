using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Security.Principal;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class ActiveDirectoryInventory
{
    public static FirmwareReportingPlan PrepareFirmwareReporting(string jobPath,string jobHash,string manifestPath,
        string manifestHash,string controller,string share,string clientExe,string clientJob,string clientSpool)
    {
        var now=DateTimeOffset.UtcNow;
        var job=FirmwareWaveJobs.LoadForReporting(jobPath,jobHash,now);
        var manifest=FirmwareReportingPlanner.ReadManifest(manifestPath,manifestHash);
        if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))controller=LocateController(null,false).Controller;
        using var ldap=Connect(controller,out string nc,out string domain);
        var accounts=ResolveReportingAccounts(ldap,nc,domain,job.Queue.Targets.Where(t=>t.Wave==job.Wave).Select(t=>t.Target));
        return FirmwareReportingPlanner.Create(job,jobHash,manifest,manifestHash,controller,domain,accounts,share,
            clientExe,clientJob,clientSpool,DateTimeOffset.UtcNow);
    }

    public static ProfileReportingPlan PrepareProfileReporting(string manifestPath,string hash,string controller,
        string share,string clientExe,string clientManifest,string clientSpool)
    {
        FleetProfileManifest manifest;
        using(var input=File.OpenRead(manifestPath))manifest=FleetProfileDeployment.LoadApproved(input,hash);
        if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))controller=LocateController(null,false).Controller;
        using var ldap=Connect(controller,out string nc,out string domain);
        var accounts=ResolveReportingAccounts(ldap,nc,domain,ProfileReportingPlanner.Targets(manifest));
        return ProfileReportingPlanner.Create(manifest,hash,controller,domain,accounts,share,
            clientExe,clientManifest,clientSpool,DateTimeOffset.UtcNow);
    }

    internal static FirmwareReportingAccount[] ResolveFirmwareReportingAccounts(string controller,string expectedDomain,IEnumerable<string> targets)
    {
        using var ldap=Connect(controller,out string nc,out string domain);
        if(!domain.Equals(expectedDomain,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Authenticated directory domain changed.");
        return ResolveReportingAccounts(ldap,nc,domain,targets);
    }

    private static FirmwareReportingAccount[] ResolveReportingAccounts(LdapConnection ldap,string nc,string domain,IEnumerable<string> targets)
    {
        var accounts=new List<FirmwareReportingAccount>();
        foreach(var target in targets)
        {
            // Only validated DNS labels appear in this exact LDAP equality filter.
            if(!DirectoryInventoryPolicy.InDomain(target,domain))
                throw new InvalidDataException("Selected target outside the authenticated domain.");
            string name=target.Split('.')[0];
            var request=new SearchRequest(nc,"(&(objectCategory=computer)(dNSHostName="+target+"))",
                SearchScope.Subtree,"dNSHostName","sAMAccountName","userAccountControl","objectSid");
            var response=BoundedSearch(ldap,request,1,out bool partial);
            if(partial||response.Entries.Count!=1)throw new InvalidDataException("Missing or ambiguous AD computer: "+target);
            var row=response.Entries[0];
            if(!DirectoryInventoryPolicy.ValidSearchBase(row.DistinguishedName,nc)||
                !Value(row,"dNSHostName").Equals(target,StringComparison.OrdinalIgnoreCase)||
                !Value(row,"sAMAccountName").Equals(name+"$",StringComparison.OrdinalIgnoreCase)||
                !uint.TryParse(Value(row,"userAccountControl"),NumberStyles.None,CultureInfo.InvariantCulture,out uint flags)||
                (flags&2)!=0||(flags&0x1000)==0||(flags&0x2000)!=0||
                !row.Attributes.Contains("objectSid"))
                throw new InvalidDataException("Target is not an enabled workstation computer account: "+target);
            var sidAttr=row.Attributes["objectSid"];
            var raw=sidAttr?.GetValues(typeof(byte[]));
            if(raw is null||raw.Length!=1||raw[0] is not byte[] bytes||bytes.Length!=28)
                throw new InvalidDataException("Missing or invalid computer SID: "+target);
            var sid=new SecurityIdentifier(bytes,0);
            if(sid.BinaryLength!=bytes.Length||!FirmwareReportingPlanner.ValidComputerSid(sid.Value))
                throw new InvalidDataException("Invalid domain computer SID: "+target);
            accounts.Add(new(target,sid.Value));
        }
        return accounts.ToArray();
    }
}
