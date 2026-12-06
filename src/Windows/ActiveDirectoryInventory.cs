using System.DirectoryServices.Protocols;
using System.Globalization;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class ActiveDirectoryInventory
{
    public static DirectoryInventoryReport Search(string controller,string prefix,string? baseDn=null)
    {
        string? domain=null,scope=null;
        try
        {
            if(!DirectoryInventoryPolicy.ValidFqdn(controller))
                return new("Blocked","Enter the domain controller's actual DNS FQDN, not an IP address or alias.");
            string filter=DirectoryInventoryPolicy.ComputerFilter(prefix);
            // Use Windows logon identity only, with explicit Kerberos, signing
            // and sealing; never retry anonymously or with a weaker bind.
            using var ldap=new LdapConnection(new LdapDirectoryIdentifier(controller,389,true,false))
                {AuthType=AuthType.Kerberos,AutoBind=false,Timeout=TimeSpan.FromSeconds(25)};
            ldap.SessionOptions.ProtocolVersion=3;
            ldap.SessionOptions.ReferralChasing=ReferralChasingOptions.None;
            ldap.SessionOptions.Signing=true;
            ldap.SessionOptions.Sealing=true;
            ldap.Bind();
            var root=(SearchResponse)ldap.SendRequest(new SearchRequest("","(objectClass=*)",
                SearchScope.Base,"defaultNamingContext","dnsHostName"));
            if(root.Entries.Count!=1||root.References.Count!=0)
                throw new InvalidDataException("Ambiguous directory RootDSE.");
            string nc=Value(root.Entries[0],"defaultNamingContext");
            string actualDc=Value(root.Entries[0],"dnsHostName");
            domain=DirectoryInventoryPolicy.DomainFromDn(nc);
            if(domain is null||!actualDc.Equals(controller,StringComparison.OrdinalIgnoreCase)||
                !DirectoryInventoryPolicy.InDomain(actualDc,domain))
                throw new InvalidDataException("Directory identity does not match the requested DC.");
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
        catch(Exception ex){return new("Unavailable",$"{ex.GetType().Name}: {ex.Message}. No directory changes attempted.",controller,domain,scope,[]);}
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
