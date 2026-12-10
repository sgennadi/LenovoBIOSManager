using System.ComponentModel;
using System.DirectoryServices.Protocols;
using System.Runtime.InteropServices;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class ActiveDirectoryInventory
{
    private sealed record LocatedController(string Controller,string Domain,string Site);
    // The DC Locator supplies a candidate, not authentication. Every use is
    // followed by a signed/sealed Kerberos LDAP bind and RootDSE identity check.
    private static LocatedController LocateController(string? domain,bool rediscover)
    {
        if(domain is not null&&!DirectoryInventoryPolicy.ValidFqdn(domain))
            throw new ArgumentException("Expected a DNS domain name.");
        const uint DirectoryRequired=0x10,KdcRequired=0x400,
            IsDnsName=0x20000,ReturnDnsName=0x40000000,ForceRediscovery=1;
        uint flags=DirectoryRequired|KdcRequired|ReturnDnsName|
            (domain is null?0:IsDnsName)|(rediscover?ForceRediscovery:0);
        IntPtr ptr=IntPtr.Zero;
        try
        {
            uint code=Native.DsGetDcNameW(null,domain,IntPtr.Zero,null,flags,out ptr);
            if(code!=0)throw new Win32Exception(unchecked((int)code));
            if(ptr==IntPtr.Zero)throw new InvalidDataException("DC Locator returned no data.");
            var info=Marshal.PtrToStructure<Native.ControllerInfo>(ptr);
            string actual=Marshal.PtrToStringUni(info.DomainName)??"";
            string host=DirectoryNavigation.NormalizeController(Marshal.PtrToStringUni(info.ControllerName),actual)
                ??throw new InvalidDataException("DC Locator returned an invalid controller identity.");
            if(domain is not null&&!actual.Equals(domain,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("DC Locator returned a different domain.");
            return new(host,actual.ToLowerInvariant(),Marshal.PtrToStringUni(info.ClientSiteName)??"");
        }
        finally{if(ptr!=IntPtr.Zero)_=Native.NetApiBufferFree(ptr);}
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct ControllerInfo
        {
            internal IntPtr ControllerName,ControllerAddress;
            internal uint AddressType;
            internal Guid DomainGuid;
            internal IntPtr DomainName,DnsForestName;
            internal uint Flags;
            internal IntPtr DcSiteName,ClientSiteName;
        }
        [DllImport("netapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        internal static extern uint DsGetDcNameW(string? computer,string? domain,IntPtr guid,
            string? site,uint flags,out IntPtr info);
        [DllImport("netapi32.dll",ExactSpelling=true)]
        internal static extern uint NetApiBufferFree(IntPtr buffer);
    }

    private static LdapConnection Connect(string controller,out string namingContext,out string domain,RemoteDomainCredential? credential=null)
    {
        namingContext="";domain="";
        if(!DirectoryInventoryPolicy.ValidFqdn(controller))throw new ArgumentException("Actual DC FQDN required.");
        credential?.RequireTarget(controller);
        var ldap=new LdapConnection(new LdapDirectoryIdentifier(controller,389,true,false))
            {AuthType=AuthType.Kerberos,AutoBind=false,Timeout=TimeSpan.FromSeconds(25)};
        try
        {
            ldap.SessionOptions.ProtocolVersion=3;
            ldap.SessionOptions.ReferralChasing=ReferralChasingOptions.None;
            ldap.SessionOptions.Signing=true;
            ldap.SessionOptions.Sealing=true;
            if(credential is null)ldap.Bind();
            else ldap.Bind(credential.LdapCredential());
            var root=(SearchResponse)ldap.SendRequest(new SearchRequest("","(objectClass=*)",SearchScope.Base,
                "defaultNamingContext","dnsHostName"));
            if(root.Entries.Count!=1||root.References.Count!=0)
                throw new InvalidDataException("Ambiguous directory RootDSE.");
            namingContext=Value(root.Entries[0],"defaultNamingContext");
            string actual=Value(root.Entries[0],"dnsHostName");
            domain=DirectoryInventoryPolicy.DomainFromDn(namingContext)
                ??throw new InvalidDataException("Invalid domain naming context.");
            if(!actual.Equals(controller,StringComparison.OrdinalIgnoreCase)||!DirectoryInventoryPolicy.InDomain(actual,domain))
                throw new InvalidDataException("Directory identity does not match the requested DC.");
            if(credential is not null&&!domain.Equals(credential.Account.Domain,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Authenticated directory domain differs from the selected session.");
            return ldap;
        }
        catch{ldap.Dispose();throw;}
    }

    internal static string ValidateInventoryCredential(RemoteDomainCredential credential,string controller)
    {
        string selected=controller.Trim();
        if(selected.Equals("auto",StringComparison.OrdinalIgnoreCase))
            selected=LocateController(credential.Account.Domain,false).Controller;
        using var ldap=Connect(selected,out _,out _,credential);
        return selected;
    }
    private static string DirectoryFailure(Exception ex,RemoteDomainCredential? credential)
    {
        if(credential is not null)return ex is LdapException ldap?
            "LDAP/Kerberos failed (LDAP "+ldap.ErrorCode+"). Check selected account, DC and permissions. No credential fallback.":
            "Directory operation failed ("+ex.GetType().Name+"). Check selected domain and target. No credential fallback.";
        return ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message)+".";
    }

    private static SearchResponse BoundedSearch(LdapConnection ldap,SearchRequest request,int limit,out bool partial)
    {
        request.SizeLimit=limit+1;request.TimeLimit=TimeSpan.FromSeconds(20);
        SearchResponse response;partial=false;
        try{response=(SearchResponse)ldap.SendRequest(request);}
        catch(DirectoryOperationException ex) when(ex.Response is SearchResponse&&
            ex.Response.ResultCode is ResultCode.SizeLimitExceeded or ResultCode.TimeLimitExceeded or ResultCode.AdminLimitExceeded)
        {response=(SearchResponse)ex.Response!;partial=true;}
        partial|=response.References.Count!=0||response.Entries.Count>limit;
        return response;
    }

    public static DirectoryContextReport Discover(string controller="auto")
    {
        using var credential=RemoteDomainSession.Acquire();
        string? selected=null,site=null,domain=null,nc=null;
        try
        {
            LocatedController? located=null;
            if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))
            {
                located=LocateController(credential?.Account.Domain,false);selected=located.Controller;site=located.Site;
            }
            else selected=controller;
            // One DC is selected by Windows; alternative DC account records
            // are inventory hints, not a reachability or authentication test.
            using var ldap=Connect(selected,out string naming,out string actualDomain,credential);
            nc=naming;domain=actualDomain;
            if(located is not null&&!domain.Equals(located.Domain,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Authenticated domain differs from DC Locator result.");
            bool partial=false;var candidates=new List<string>();
            try
            {
                var request=new SearchRequest(nc,
                    "(&(objectCategory=computer)(|(primaryGroupID=516)(primaryGroupID=521))(!(userAccountControl:1.2.840.113556.1.4.803:=2)))",
                    SearchScope.Subtree,"dNSHostName");
                var rows=BoundedSearch(ldap,request,DirectoryNavigation.MaxControllers,out partial);
                foreach(SearchResultEntry row in rows.Entries)
                {
                    if(candidates.Count>=DirectoryNavigation.MaxControllers){partial=true;break;}
                    string dns=Value(row,"dNSHostName");
                    if(!DirectoryInventoryPolicy.InDomain(dns,domain)){partial=true;continue;}
                    candidates.Add(dns);
                }
            }
            catch(Exception){partial=true;}
            return new(partial?"Partial":"Complete",
                partial?"Selected DC authenticated; alternative DC inventory incomplete. Manual selection remains available.":
                    "Selected DC authenticated. Other DC names are directory candidates, not independently contacted.",
                selected,domain,nc,site,DirectoryNavigation.ControllerChoices(selected,domain,candidates));
        }
        catch(Exception ex){return new("Unavailable",DirectoryFailure(ex,credential)+" Enter a reachable DC FQDN if automatic discovery fails.",
            selected,domain,nc,site,[]);}
    }

    public static DirectoryChildrenReport Children(string controller,string? baseDn=null)
    {
        using var credential=RemoteDomainSession.Acquire();
        string? domain=null,scope=null;
        try
        {
            if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))controller=LocateController(credential?.Account.Domain,false).Controller;
            using var ldap=Connect(controller,out string nc,out string actual,credential);
            domain=actual;scope=string.IsNullOrWhiteSpace(baseDn)?nc:baseDn;
            if(!DirectoryInventoryPolicy.ValidSearchBase(scope,nc))
                throw new ArgumentException("Search base outside the authenticated domain.");
            // One level only, no recursive forest or domain-wide enumeration.
            var request=new SearchRequest(scope,"(|(objectClass=organizationalUnit)(objectClass=container))",
                SearchScope.OneLevel,"name","objectClass");
            var response=BoundedSearch(ldap,request,DirectoryNavigation.MaxChildren,out bool partial);
            var rows=new List<DirectoryNode>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(SearchResultEntry row in response.Entries)
            {
                if(rows.Count>=DirectoryNavigation.MaxChildren){partial=true;break;}
                string name=Value(row,"name");
                string[] classes=row.Attributes.Contains("objectClass")?
                    row.Attributes["objectClass"].GetValues(typeof(string)).OfType<string>().ToArray():[];
                var node=new DirectoryNode(name,row.DistinguishedName,
                    classes.Contains("organizationalUnit",StringComparer.OrdinalIgnoreCase)?"OU":
                    classes.Contains("container",StringComparer.OrdinalIgnoreCase)?"Container":"Unknown");
                if(!DirectoryNavigation.ValidNode(node,scope,nc)||!seen.Add(node.DistinguishedName))
                {partial=true;continue;}
                rows.Add(node);
            }
            return new(partial?"Partial":"Complete",partial?"Child list incomplete or limited; use a known DN if needed.":
                "Read-only one-level directory navigation.",controller,domain,scope,
                rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch(Exception ex){return new("Unavailable",DirectoryFailure(ex,credential),controller,domain,scope,[]);}
    }
}
