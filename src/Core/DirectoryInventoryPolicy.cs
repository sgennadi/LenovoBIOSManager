namespace LenovoBiosManager.Core;

public sealed record DirectoryComputer(string Name,string DnsHostName,string DistinguishedName,
    string OperatingSystem,bool? Enabled)
{
    public string State=>Enabled==true?"Enabled":Enabled==false?"Disabled":"Unknown";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ObjectGuid{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? UsnChanged{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastLogonUtc{get;init;}
}
public sealed record DirectoryInventoryReport(string Status,string Message,string? Controller=null,
    string? Domain=null,string? BaseDn=null,DirectoryComputer[]? Computers=null);

public sealed record RemoteInventoryReport(string Status,string Message,string Target,Inventory? Inventory=null)
{
    // Live UI evidence; keep the established JSON/CLI/batch schema.
    [System.Text.Json.Serialization.JsonIgnore]
    public RemoteDiagnostic? Diagnostic{get;init;}
}

public static class DirectoryInventoryPolicy
{
    public const int MaxComputers=200;
    // Larger, paged GUI roster. Existing batch and CLI search limits are unchanged.
    public const int MaxRosterComputers=100000;
    public const int RosterLdapPageSize=500;
    public const int MaxRosterPages=512;
    public static readonly TimeSpan RosterDeadline=TimeSpan.FromMinutes(5);
    public const int RosterViewPageSize=50;
    public static string[] ActivityFilters()=>["All activity","Recent (<90 days)","90+ days","120+ days","180+ days","365+ days","Unknown / never"];
    public static bool MatchesActivity(DirectoryComputer computer,string filter,DateTimeOffset now)
    {
        if(filter=="All activity")return true;
        if(computer.LastLogonUtc is not DateTimeOffset last||last>now)return filter=="Unknown / never";
        double days=(now-last).TotalDays;
        return filter switch{"Recent (<90 days)"=>days<90,"90+ days"=>days>=90,"120+ days"=>days>=120,
            "180+ days"=>days>=180,"365+ days"=>days>=365,_=>false};
    }
    public static string RosterFilter(string prefix)=>prefix.Length==0?"(objectCategory=computer)":ComputerFilter(prefix);
    public static bool ValidLabel(string? value)=>value is {Length:>=1 and <=63}&&
        char.IsAsciiLetterOrDigit(value[0])&&char.IsAsciiLetterOrDigit(value[^1])&&
        value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-');

    public static bool ValidFqdn(string? value)
    {
        if(value is not {Length:>=3 and <=253})return false;
        var labels=value.Split('.');
        return labels.Length>=2&&labels.All(ValidLabel)&&labels[^1].Any(char.IsAsciiLetter)&&
            !System.Net.IPAddress.TryParse(value,out _)&&
            !value.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&
            !value.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase);
    }

    public static bool ValidPrefix(string? value)=>value is {Length:>=1 and <=63}&&
        char.IsAsciiLetterOrDigit(value[0])&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-');

    public static string ComputerFilter(string prefix)
    {
        if(!ValidPrefix(prefix))throw new ArgumentException("Enter a literal computer-name prefix (letters, digits, hyphen).");
        // No arbitrary LDAP filter fragments or wildcard input.
        return "(&(objectCategory=computer)(name="+prefix+"*))";
    }

    public static string? DomainFromDn(string? dn)
    {
        if(dn is not {Length:>=3 and <=1024})return null;
        var parts=dn.Split(',');
        if(parts.Any(p=>!p.StartsWith("DC=",StringComparison.OrdinalIgnoreCase)||!ValidLabel(p[3..])))
            return null;
        string domain=string.Join(".",parts.Select(p=>p[3..])).ToLowerInvariant();
        return ValidFqdn(domain)?domain:null;
    }

    public static bool InDomain(string? host,string? domain)=>
        ValidFqdn(host)&&ValidFqdn(domain)&&host!.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase);

    public static bool ValidSearchBase(string? value,string namingContext)=>
        value is {Length:>=1 and <=2048}&&!value.Any(char.IsControl)&&
        (value.Equals(namingContext,StringComparison.OrdinalIgnoreCase)||
            value.EndsWith(","+namingContext,StringComparison.OrdinalIgnoreCase));
    // The directory server parses the DN and enforces its naming contexts.
    // The textual suffix check is an additional guard, not a DN parser.

    public static bool Eligible(DirectoryComputer item,string domain)=>
        item.Enabled==true&&InDomain(item.DnsHostName,domain)&&
        ValidLabel(item.Name)&&item.DnsHostName.Split('.')[0].Equals(item.Name,StringComparison.OrdinalIgnoreCase);

    public static bool IdentityMatches(string target,string? reportedHost,string? reportedDomain,bool domainJoined)
    {
        if(!domainJoined||!ValidFqdn(target)||!ValidFqdn(reportedDomain)||string.IsNullOrWhiteSpace(reportedHost))return false;
        string name=ValidLabel(reportedHost)?reportedHost+"."+reportedDomain:reportedHost;
        return InDomain(name,reportedDomain)&&target.Equals(name,StringComparison.OrdinalIgnoreCase);
    }

    public static string KerberosAuthority(string target)
    {
        if(!ValidFqdn(target))throw new ArgumentException("A target computer FQDN is required.");
        return "Kerberos:HOST/"+target.ToLowerInvariant();
    }
}
