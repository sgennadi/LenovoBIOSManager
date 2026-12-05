using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace LenovoBiosManager.Core;

public sealed record FirmwareCandidate(string Id,string Version,string ReleaseDate,string DescriptorUrl,string InstallerUrl,string? ReadmeUrl,string Comparison);
public sealed record FirmwareCatalogReport(string Status,string MachineType,string WindowsVersion,string InstalledBios,string CatalogUrl,FirmwareCandidate[] Candidates,string[] Warnings);

public static class FirmwareCatalog
{
    public static string? MachineType(string? model)
    {
        if(string.IsNullOrWhiteSpace(model))return null;
        model=model.Trim().ToUpperInvariant();
        return model.Length>=4&&char.IsAsciiDigit(model[0])&&char.IsAsciiDigit(model[1])&&
            model[..4].All(char.IsAsciiLetterOrDigit)?model[..4]:null;
    }
    public static Uri CatalogUri(string mt,string windows)
    {
        if(mt.Length!=4||MachineType(mt)!=mt.ToUpperInvariant()||windows is not ("10" or "11"))
            throw new ArgumentException("Four-character machine type and Windows 10 or 11 required.");
        return new($"https://download.lenovo.com/catalog/{mt.ToUpperInvariant()}_win{windows}.xml");
    }
    public static bool OfficialFile(Uri uri,string extension)=>uri.IsAbsoluteUri&&uri.Scheme=="https"&&
        uri.IdnHost.Equals("download.lenovo.com",StringComparison.OrdinalIgnoreCase)&&uri.IsDefaultPort&&
        uri.UserInfo.Length==0&&uri.Query.Length==0&&uri.Fragment.Length==0&&
        uri.AbsolutePath.Length is >1 and <=1024&&
        uri.AbsolutePath.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '_' or '-' or '.')&&
        uri.AbsolutePath.EndsWith(extension,StringComparison.OrdinalIgnoreCase);
    private static Uri Resolve(Uri origin,string value,string extension)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>2048||
            !Uri.TryCreate(origin,value.Trim(),out var uri)||!OfficialFile(uri,extension))
            throw new InvalidDataException("Unexpected package URL.");
        return uri;
    }
    private static XElement Parse(Stream input,long maxChars,string rootName)
    {
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=maxChars});
        var root=XDocument.Load(reader).Root;
        if(root is null||root.Name!=rootName)throw new InvalidDataException("Unrecognized XML root.");
        return root;
    }
    private static XElement? Child(XElement? node,string name)=>node?.Elements().SingleOrDefault(
        e=>e.Name.NamespaceName==""&&e.Name.LocalName.Equals(name,StringComparison.OrdinalIgnoreCase));
    private static string Field(XElement node,string name)
    {
        string value=((string?)node.Attribute(name)??(string?)Child(node,name)??"").Trim();
        if(value.Length>2048||value.Any(char.IsControl))throw new InvalidDataException("Invalid descriptor field.");
        return value;
    }
    public static Uri[] ReadCatalog(Stream input,Uri origin)
    {
        if(!OfficialFile(origin,".xml"))throw new ArgumentException("Official catalog required.");
        var root=Parse(input,8*1024*1024,"packages");
        var rows=root.Elements("package").ToArray();
        if(rows.Length>10000)throw new InvalidDataException("Catalog too large.");
        if(rows.Length==0&&root.HasElements)throw new InvalidDataException("Unrecognized catalog records.");
        var found=new List<Uri>();
        foreach(var row in rows)
        {
            if(!Field(row,"category").Contains("BIOS UEFI",StringComparison.OrdinalIgnoreCase))continue;
            var uri=Resolve(origin,Field(row,"location"),".xml");
            if(!found.Contains(uri))found.Add(uri);
            if(found.Count>32)throw new InvalidDataException("Too many BIOS descriptors.");
        }
        return found.ToArray();
    }
    public static FirmwareCandidate ReadDescriptor(Stream input,Uri origin,string installed)
    {
        if(!OfficialFile(origin,".xml"))throw new ArgumentException("Official descriptor required.");
        var root=Parse(input,1024*1024,"Package");
        string version=Field(root,"version");
        if(version.Length==0)throw new InvalidDataException("Missing package version.");
        string id=Field(root,"id");
        if(id.Length==0)id=Path.GetFileNameWithoutExtension(origin.AbsolutePath);
        var files=Child(root,"Files");
        Uri? FileUrl(string group,bool required)
        {
            var rows=Child(files,group)?.Elements("File").ToArray()??[];
            if(rows.Length==0&&!required)return null;
            if(rows.Length!=1)throw new InvalidDataException("Unexpected package file count.");
            string name=Field(rows[0],"Name");
            if(name.Length==0||name.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('_' or '-' or '.'))||
                name is "." or "..")throw new InvalidDataException("Invalid package filename.");
            string ext=Path.GetExtension(name).ToLowerInvariant();
            if(required?ext!=".exe":ext is not (".txt" or ".html" or ".htm"))
            {
                if(required)throw new InvalidDataException("Unsupported installer format.");
                return null;
            }
            return Resolve(origin,name,ext);
        }
        return new(id,version,Field(root,"ReleaseDate"),origin.AbsoluteUri,FileUrl("Installer",true)!.AbsoluteUri,
            FileUrl("Readme",false)?.AbsoluteUri,Compare(installed,version));
    }
    // Revision hint only. Never infer update eligibility from arbitrary version strings.
    private static readonly Regex Code=new(@"(?<![A-Z0-9])([A-Z0-9]{3}(?:ET|KT))([0-9A-F]{2})([AW])(?![A-Z0-9])",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    public static string Compare(string installed,string available)
    {
        if(string.IsNullOrWhiteSpace(installed)||string.IsNullOrWhiteSpace(available)||
            installed.Length>512||available.Length>512)return "Review version";
        var a=Code.Matches(installed.ToUpperInvariant());var b=Code.Matches(available.ToUpperInvariant());
        if(a.Count!=1||b.Count!=1)return "Review version";
        var x=a[0];var y=b[0];
        if(x.Groups[1].Value!=y.Groups[1].Value||x.Groups[3].Value!=y.Groups[3].Value)return "Different image family";
        if(x.Value==y.Value)return "Same image code";
        if(!x.Groups[1].Value.EndsWith("KT",StringComparison.Ordinal))return "Review version";
        return Convert.ToInt32(y.Groups[2].Value,16)>Convert.ToInt32(x.Groups[2].Value,16)?
            "Higher revision (review)":"Lower revision (review)";
    }
}
