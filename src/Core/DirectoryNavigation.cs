namespace LenovoBiosManager.Core;

public sealed record DirectoryContextReport(string Status,string Message,string? Controller=null,
    string? Domain=null,string? NamingContext=null,string? Site=null,string[]? Controllers=null);
public sealed record DirectoryNode(string Name,string DistinguishedName,string Kind);
public sealed record DirectoryChildrenReport(string Status,string Message,string Controller,
    string? Domain=null,string? BaseDn=null,DirectoryNode[]? Children=null);

public static class DirectoryNavigation
{
    public const int MaxChildren=500,MaxControllers=128;
    // AD names can contain escaped commas, backslashes, and hex escapes.
    // Never split a DN using string.Split(',') for this operation.
    public static string? ParentDn(string? dn)
    {
        if(dn is not {Length:>0 and <=2048}||dn.Any(char.IsControl))return null;
        for(int i=0;i<dn.Length;i++)
        {
            if(dn[i]=='\\')
            {
                if(++i==dn.Length)return null;
                continue;
            }
            if(dn[i]==',')return i>0&&i<dn.Length-1?dn[(i+1)..]:null;
        }
        return null;
    }
    public static bool IsChild(string? child,string parent,string namingContext)=>
        DirectoryInventoryPolicy.ValidSearchBase(parent,namingContext)&&
        DirectoryInventoryPolicy.ValidSearchBase(child,namingContext)&&
        string.Equals(ParentDn(child),parent,StringComparison.OrdinalIgnoreCase);
    public static bool ValidNode(DirectoryNode node,string parent,string namingContext)=>
        node.Name is {Length:>0 and <=256}&&!node.Name.Any(char.IsControl)&&
        node.Kind is "OU" or "Container"&&IsChild(node.DistinguishedName,parent,namingContext);
    public static string? NormalizeController(string? nativeName,string? domain)
    {
        if(nativeName is null||!nativeName.StartsWith(@"\\",StringComparison.Ordinal))return null;
        string host=nativeName[2..].ToLowerInvariant();
        return DirectoryInventoryPolicy.InDomain(host,domain)?host:null;
    }
    public static string[] ControllerChoices(string selected,string domain,IEnumerable<string> candidates)=>
        new[]{selected}.Concat(candidates)
            .Where(c=>DirectoryInventoryPolicy.InDomain(c,domain))
            .Select(c=>c.ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxControllers).ToArray();
}
