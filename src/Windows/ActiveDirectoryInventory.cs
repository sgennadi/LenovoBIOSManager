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
        string? domain=null,scope=null;
        var rows=new List<DirectoryComputer>();
        var reasons=new HashSet<string>(StringComparer.Ordinal);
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
            var request=new SearchRequest(scope,filter,SearchScope.Subtree,
                "name","dNSHostName","operatingSystem","userAccountControl"){TimeLimit=TimeSpan.FromSeconds(20)};
            var paging=new PageResultRequestControl(DirectoryInventoryPolicy.RosterLdapPageSize){IsCritical=true};
            request.Controls.Add(paging);
            // This operation is deliberately limited to the authenticated
            // default naming context. Do not request subordinate NC referrals.
            request.Controls.Add(new DirectoryControl(DirectoryInventoryPolicy.RosterDomainScopeOid,null,true,true));
            var deadline=System.Diagnostics.Stopwatch.StartNew();
            int observed=0,pages=0,referrals=0,invalid=0,repeatedDn=0;
            var dnsSeen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dnSeen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Bound by entries, time and number of pages even if a DC returns
            // repeated/malformed pages or undersized pages with a cookie.
            for(int page=0;page<DirectoryInventoryPolicy.MaxRosterPages;page++)
            {
                if(deadline.Elapsed>=TimeSpan.FromSeconds(DirectoryInventoryPolicy.RosterDeadlineSeconds))
                {reasons.Add("90-second LDAP page budget reached");break;}
                SearchResponse response;
                bool terminalError=false;
                try{response=(SearchResponse)ldap.SendRequest(request);}
                catch(DirectoryOperationException ex) when(ex.Response is SearchResponse&&
                    ex.Response.ResultCode is ResultCode.SizeLimitExceeded or ResultCode.TimeLimitExceeded or ResultCode.AdminLimitExceeded)
                {
                    response=(SearchResponse)ex.Response!;terminalError=true;
                    reasons.Add("DC returned "+response.ResultCode);
                }
                pages++;referrals+=response.References.Count;
                foreach(SearchResultEntry entry in response.Entries)
                {
                    if(observed>=DirectoryInventoryPolicy.MaxRosterComputers)
                    {reasons.Add("10,000-account safety limit reached");break;}
                    observed++;
                    string name=Value(entry,"name"),dns=Value(entry,"dNSHostName"),os=Value(entry,"operatingSystem"),dn=entry.DistinguishedName;
                    if(!DirectoryInventoryPolicy.ValidSearchBase(dn,nc)||!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    {invalid++;continue;}
                    if(!dnSeen.Add(dn))
                    {
                        repeatedDn++;
                        if(DirectoryInventoryPolicy.ValidFqdn(dns))duplicates.Add(dns);
                        continue;
                    }
                    if(DirectoryInventoryPolicy.ValidFqdn(dns)&&!dnsSeen.Add(dns))
                    {duplicates.Add(dns);}
                    bool? enabled=uint.TryParse(Value(entry,"userAccountControl"),NumberStyles.None,CultureInfo.InvariantCulture,out uint flags)
                        ?(flags&2)==0:null;
                    rows.Add(new(name,dns,dn,os,enabled));
                }
                if(terminalError)break;
                var controls=response.Controls.OfType<PageResultResponseControl>().ToArray();
                if(controls.Length!=1){reasons.Add("Missing or ambiguous LDAP paging response control");break;}
                byte[] cookie=controls[0].Cookie;
                if(cookie.Length==0)break;
                if(observed>=DirectoryInventoryPolicy.MaxRosterComputers)
                {reasons.Add("10,000-account safety limit reached with more pages available");break;}
                if(page==DirectoryInventoryPolicy.MaxRosterPages-1)
                {reasons.Add("100-page safety limit reached");break;}
                if(cookie.Length>65536){reasons.Add("Invalid oversized LDAP paging cookie");break;}
                paging.Cookie=cookie;
            }
            if(referrals!=0)reasons.Add($"{referrals} unexpected continuation reference(s), not followed");
            if(invalid!=0)reasons.Add($"{invalid} invalid or out-of-scope account row(s)");
            if(repeatedDn!=0)reasons.Add($"{repeatedDn} repeated distinguished name(s)");
            int excluded=rows.RemoveAll(r=>duplicates.Contains(r.DnsHostName));
            if(excluded!=0)reasons.Add($"{excluded} ambiguous duplicate DNS account(s) excluded");
            return new(reasons.Count>0?"Partial":"Complete",
                DirectoryInventoryPolicy.RosterMessage(pages,observed,rows.Count,reasons),
                controller,domain,scope,rows.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ThenBy(r=>r.DistinguishedName,StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch(Exception ex)
        {
            // A later-page failure must not silently present a partial list as complete.
            // Do not use partially validated accounts from a failed authentication.
            return new("Unavailable",DirectoryFailure(ex,credential)+" No directory changes attempted.",controller,domain,scope,[]);
        }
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
