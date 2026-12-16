using System.DirectoryServices.Protocols;
using System.Globalization;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class ActiveDirectoryInventory
{
    public static DirectoryInventoryReport Search(string controller,string prefix,string? baseDn=null)
    {
        using var credential=RemoteDomainSession.Acquire();
        string? domain=null,scope=null;
        try
        {
            if(!controller.Equals("auto",StringComparison.OrdinalIgnoreCase)&&!DirectoryInventoryPolicy.ValidFqdn(controller))
                return new("Blocked","Enter the domain controller's actual DNS FQDN, not an IP address or alias.");
            string filter=DirectoryInventoryPolicy.ComputerFilter(prefix);
            if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))
                controller=LocateController(credential?.Account.Domain,false).Controller;
            using var ldap=Connect(controller,out string nc,out string actualDomain,credential);
            domain=actualDomain;
            scope=string.IsNullOrWhiteSpace(baseDn)?nc:baseDn;
            if(!DirectoryInventoryPolicy.ValidSearchBase(scope,nc))
                throw new ArgumentException("Search base must be inside the DC's default domain naming context.");
            var request=new SearchRequest(scope,filter,SearchScope.Subtree,
                "name","dNSHostName","operatingSystem","userAccountControl"){
                    SizeLimit=DirectoryInventoryPolicy.MaxComputers+1,TimeLimit=TimeSpan.FromSeconds(20)};
            SearchResponse response;
            bool partial=false;
            try{response=(SearchResponse)ldap.SendRequest(request);}
            catch(DirectoryOperationException ex) when(ex.Response is SearchResponse &&
                ex.Response.ResultCode is ResultCode.SizeLimitExceeded or ResultCode.TimeLimitExceeded or ResultCode.AdminLimitExceeded)
            {response=(SearchResponse)ex.Response!;partial=true;}
            partial|=response.References.Count!=0||response.Entries.Count>DirectoryInventoryPolicy.MaxComputers;
            var rows=new List<DirectoryComputer>();
            foreach(SearchResultEntry entry in response.Entries)
            {
                if(rows.Count>=DirectoryInventoryPolicy.MaxComputers)break;
                string name=Value(entry,"name"),dns=Value(entry,"dNSHostName"),os=Value(entry,"operatingSystem");
                string dn=entry.DistinguishedName;
                if(!DirectoryInventoryPolicy.ValidSearchBase(dn,nc)||!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                {partial=true;continue;}
                bool? enabled=uint.TryParse(Value(entry,"userAccountControl"),NumberStyles.None,CultureInfo.InvariantCulture,out uint flags)
                    ?(flags&2)==0:null;
                rows.Add(new(name,dns,dn,os,enabled));
            }
            // Duplicate DNS identities must not be presented as eligible.
            var duplicates=rows.Where(r=>DirectoryInventoryPolicy.ValidFqdn(r.DnsHostName))
                .GroupBy(r=>r.DnsHostName,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)
                .Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(duplicates.Count>0){partial=true;rows.RemoveAll(r=>duplicates.Contains(r.DnsHostName));}
            return new(partial?"Partial":"Complete",
                partial?"Directory results limited, ambiguous or incomplete. Narrow the prefix or search base.":
                    "Read-only directory computer search. AD data is not proof that a host is online or Lenovo.",
                controller,domain,scope,rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch(Exception ex){return new("Unavailable",DirectoryFailure(ex,credential)+" No directory changes attempted.",controller,domain,scope,[]);}
    }


    // Explicit connection or refresh in the GUI. Page the authenticated
    // default naming context only; do not follow referrals or enumerate a forest.
    public static DirectoryInventoryReport ListComputers(string controller,string prefix="",string? baseDn=null)
    {
        using var credential=RemoteDomainSession.Acquire();
        return ListComputersCore(controller,prefix,baseDn,credential,CancellationToken.None);
    }

    // A GUI view owns one in-memory snapshot. Enterprise jobs always use the full reader.
    public static Func<string,string,string?,DirectoryInventoryReport> CreateRosterReader()
    {
        DirectoryRosterRefresh? saved=null;
        return (controller,prefix,baseDn)=>{
            var prior=saved;saved=null;
            using var credential=RemoteDomainSession.Acquire();
            return ListComputersCore(controller,prefix,baseDn,credential,CancellationToken.None,prior,next=>saved=next);
        };
    }

    private static Guid? Invocation(LdapConnection ldap)
    {
        try
        {
            var root=(SearchResponse)ldap.SendRequest(new SearchRequest("","(objectClass=*)",SearchScope.Base,"dsServiceName"));
            if(root.Entries.Count!=1||root.References.Count!=0)return null;
            string service=Value(root.Entries[0],"dsServiceName");
            if(string.IsNullOrWhiteSpace(service))return null;
            var result=(SearchResponse)ldap.SendRequest(new SearchRequest(service,"(objectClass=*)",SearchScope.Base,"invocationId"));
            if(result.Entries.Count==1&&result.References.Count==0&&
                result.Entries[0].Attributes["invocationId"]?.GetValues(typeof(byte[])) is [byte[] {Length:16} bytes])
                return new Guid(bytes);
        }
        catch(DirectoryOperationException ex) when(ex.Response?.ResultCode is ResultCode.InsufficientAccessRights or ResultCode.NoSuchObject){}
        return null;
    }

    internal static DirectoryInventoryReport ListComputersCore(string controller,string prefix,string? baseDn,
        RemoteDomainCredential? credential,CancellationToken cancellation,
        DirectoryRosterRefresh? prior=null,Action<DirectoryRosterRefresh?>? save=null)
    {
        string? domain=null,scope=null;
        try
        {
            if(!controller.Equals("auto",StringComparison.OrdinalIgnoreCase)&&!DirectoryInventoryPolicy.ValidFqdn(controller))
                return new("Blocked","Enter the domain controller's actual DNS FQDN.");
            string filter=DirectoryInventoryPolicy.RosterFilter(prefix);
            if(controller.Equals("auto",StringComparison.OrdinalIgnoreCase))
                controller=LocateController(credential?.Account.Domain,false).Controller;
            using var ldap=Connect(controller,out string nc,out string actualDomain,credential);
            domain=actualDomain;scope=string.IsNullOrWhiteSpace(baseDn)?nc:baseDn;
            if(!DirectoryInventoryPolicy.ValidSearchBase(scope,nc))
                return new("Blocked","Search base must be in the authenticated domain.",controller,domain,scope,[]);
            var deadline=System.Diagnostics.Stopwatch.StartNew();
            int pages=0;
            RosterScope? identity=null;
            if(save is not null&&Invocation(ldap) is Guid invocation&&invocation!=Guid.Empty)
                identity=new(RemoteBiosInventory.EnterpriseOwnerKey(credential),controller,invocation,domain,scope,prefix);
            DirectoryInventoryReport? result=null;
            if(identity is not null&&prior?.Matches(identity)==true)
            {
                var membership=Read(filter,true);
                if(membership.Status=="Complete")
                    result=prior.Reconcile(identity,membership,ids=>{
                        string clauses=string.Concat(ids.Select(id=>"(objectGUID="+
                            string.Concat(id.ToByteArray().Select(b=>"\\"+b.ToString("X2")))+")"));
                        return Read("(&"+filter+"(|"+clauses+"))",false);
                    });
            }
            result??=Read(filter,false);
            if(identity is not null)save?.Invoke(DirectoryRosterRefresh.Capture(identity,result));
            return result;

            DirectoryInventoryReport Read(string query,bool keysOnly)
            {
                var rows=new List<DirectoryComputer>();
                bool partial=false;
                string[] fields=keysOnly?["objectGUID","uSNChanged"]:
                    ["name","dNSHostName","operatingSystem","userAccountControl","objectGUID","uSNChanged","lastLogonTimestamp"];
                var request=new SearchRequest(scope,query,SearchScope.Subtree,fields){TimeLimit=TimeSpan.FromSeconds(20)};
                var paging=new PageResultRequestControl(DirectoryInventoryPolicy.RosterLdapPageSize){IsCritical=true};
                request.Controls.Add(paging);
                int observed=0;
                var dnsSeen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var dnSeen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Bound by entries, time and number of pages even if a DC returns
                // repeated/malformed pages or undersized pages with a cookie.
                for(int page=0;page<DirectoryInventoryPolicy.MaxRosterPages;page++)
                {
                    if(++pages>DirectoryInventoryPolicy.MaxRosterPages||cancellation.IsCancellationRequested||deadline.Elapsed>=DirectoryInventoryPolicy.RosterDeadline){partial=true;break;}
                    SearchResponse response;
                    bool terminalError=false;
                    try{response=(SearchResponse)ldap.SendRequest(request);}
                    catch(DirectoryOperationException ex) when(ex.Response is SearchResponse&&
                        ex.Response.ResultCode is ResultCode.SizeLimitExceeded or ResultCode.TimeLimitExceeded or ResultCode.AdminLimitExceeded)
                    {response=(SearchResponse)ex.Response!;partial=true;terminalError=true;}
                    partial|=response.References.Count!=0;
                    int previousUnique=dnSeen.Count;
                    foreach(SearchResultEntry entry in response.Entries)
                    {
                        if(observed>=DirectoryInventoryPolicy.MaxRosterComputers){partial=true;break;}
                        observed++;
                        string name=Value(entry,"name"),dns=Value(entry,"dNSHostName"),os=Value(entry,"operatingSystem"),dn=entry.DistinguishedName;
                        if(!DirectoryInventoryPolicy.ValidSearchBase(dn,scope)||(!keysOnly&&!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)))
                        {partial=true;continue;}
                        if(!dnSeen.Add(dn))
                        {
                            partial=true;
                            if(DirectoryInventoryPolicy.ValidFqdn(dns))duplicates.Add(dns);
                            continue;
                        }
                        if(DirectoryInventoryPolicy.ValidFqdn(dns)&&!dnsSeen.Add(dns))
                        {partial=true;duplicates.Add(dns);}
                        bool? enabled=uint.TryParse(Value(entry,"userAccountControl"),NumberStyles.None,CultureInfo.InvariantCulture,out uint flags)
                            ?(flags&2)==0:null;
                        Guid? id=ObjectGuid(entry);
                        if(id is null)partial=true;
                        long? usn=long.TryParse(Value(entry,"uSNChanged"),NumberStyles.None,CultureInfo.InvariantCulture,out long changed)&&changed>0?changed:null;
                        DateTimeOffset? last=null;
                        if(long.TryParse(Value(entry,"lastLogonTimestamp"),NumberStyles.None,CultureInfo.InvariantCulture,out long stamp)&&
                            stamp>0&&stamp<=DateTime.UtcNow.AddDays(1).ToFileTimeUtc())
                            last=DateTimeOffset.FromFileTime(stamp).ToUniversalTime();
                        rows.Add(new(name,dns,dn,os,enabled){ObjectGuid=id,UsnChanged=usn,LastLogonUtc=last});
                    }
                    if(terminalError||(partial&&keysOnly))break;
                    var controls=response.Controls.OfType<PageResultResponseControl>().ToArray();
                    if(controls.Length!=1){partial=true;break;}
                    byte[] cookie=controls[0].Cookie;
                    if(cookie.Length==0)break;
                    if(observed>=DirectoryInventoryPolicy.MaxRosterComputers||page==DirectoryInventoryPolicy.MaxRosterPages-1||
                        cookie.Length>65536||dnSeen.Count==previousUnique)
                    {partial=true;break;}
                    paging.Cookie=cookie;
                }
                if(keysOnly)return new(partial?"Partial":"Complete","Membership",controller,domain,scope,rows.ToArray());
                var duplicateIds=rows.Where(r=>r.ObjectGuid is not null).GroupBy(r=>r.ObjectGuid)
                    .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
                if(duplicateIds.Count>0)partial=true;
                rows.RemoveAll(r=>duplicates.Contains(r.DnsHostName)||duplicateIds.Contains(r.ObjectGuid));
                return new(partial?"Partial":"Complete",partial?
                    "Paged AD list incomplete or limited. Narrow OU or optional prefix; displayed accounts are not the entire domain.":
                    "Paged AD list loaded. Directory accounts alone do not prove online status or firmware access.",
                    controller,domain,scope,rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.DistinguishedName,StringComparer.OrdinalIgnoreCase).ToArray());
            }
        }
        catch(Exception ex)
        {
            // A later-page failure must not silently present a partial list as complete.
            // Do not use partially validated accounts from a failed authentication.
            return new("Unavailable",DirectoryFailure(ex,credential)+" No directory changes attempted.",controller,domain,scope,[]);
        }
    }

    private static Guid? ObjectGuid(SearchResultEntry entry)
    {
        if(!entry.Attributes.Contains("objectGUID"))return null;
        var values=entry.Attributes["objectGUID"]?.GetValues(typeof(byte[]));
        if(values is not {Length:1}||values[0] is not byte[] {Length:16} bytes)return null;
        Guid id=new(bytes);return id==Guid.Empty?null:id;
    }

    private static string Value(SearchResultEntry entry,string name)
    {
        if(!entry.Attributes.Contains(name))return "";
        var attr=entry.Attributes[name];
        if(attr is null||attr.Count!=1)return "";
        object[] values=attr.GetValues(typeof(string));
        string value=values.Length==1&&values[0] is string text?text:"";
        return value.Length<=2048&&!value.Any(char.IsControl)?value:"";
    }
}
