using System.Xml;
using System.Xml.Linq;

namespace LenovoBiosManager.Core;

public sealed record WimImage(uint Index,string Name,string Architecture,string InstallationType,string Flags);
public sealed record WimReport(uint ImageCount,uint BootIndex,ushort PartNumber,ushort TotalParts,
    long FileSize,WimImage[] Images,string[] Warnings)
{
    public WimImage? BootImage => Images.SingleOrDefault(i=>i.Index==BootIndex);
    public bool Eligible => Warnings.Length==0 && BootIndex>0 && BootIndex<=ImageCount &&
        PartNumber==1 && TotalParts==1 && ImageCount==(uint)Images.Length &&
        FileSize>0 && FileSize<=8L*1024*1024*1024 &&
        BootImage is {Architecture:"9",InstallationType:"WindowsPE"};
}
public static class WimMetadata
{
    public static WimImage[] Parse(string xml)
    {
        using var reader=XmlReader.Create(new StringReader(xml.Trim('\uFEFF','\0')),new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024});
        var doc=XDocument.Load(reader);
        if(doc.Root?.Name!="WIM")throw new InvalidDataException("Expected WIM metadata root.");
        var images=new List<WimImage>();
        foreach(var item in doc.Root.Elements("IMAGE"))
        {
            if(!uint.TryParse((string?)item.Attribute("INDEX"),out uint index)||index==0||
                images.Any(i=>i.Index==index)||images.Count>=1024)
                throw new InvalidDataException("Invalid or duplicate WIM image index.");
            var windows=item.Element("WINDOWS");
            string type=((string?)windows?.Element("INSTALLATIONTYPE")??"").Trim();
            if(type.Equals("WindowsPE",StringComparison.OrdinalIgnoreCase))type="WindowsPE";
            images.Add(new(index,((string?)item.Element("NAME")??"").Trim(),
                ((string?)windows?.Element("ARCH")??"").Trim(),type,
                ((string?)item.Element("FLAGS")??"").Trim()));
        }
        return images.ToArray();
    }
    public static bool IsSdiHeader(ReadOnlySpan<byte> header)=>
        header.Length>=8&&header[..8].SequenceEqual("$SDI0001"u8);
}
public static class WimBcdPlan
{
    public static string[][] Build(string store,string wim,string sdi,Guid loaderId,Guid ramdiskId)
    {
        if(loaderId==Guid.Empty||ramdiskId==Guid.Empty||loaderId==ramdiskId)
            throw new ArgumentException("Unique BCD object identifiers required.");
        var (drive,wimRelative)=SplitLocal(wim);
        var (sdiDrive,sdiRelative)=SplitLocal(sdi);
        var (storeDrive,_)=SplitLocal(store);
        if(!drive.Equals(sdiDrive,StringComparison.OrdinalIgnoreCase)||
            !drive.Equals(storeDrive,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use the same local staging volume.");
        string loader=loaderId.ToString("B"),ram=ramdiskId.ToString("B");
        string device=$"ramdisk=[{drive}]{wimRelative},{ram}";
        string[] Cmd(params string[] args)=>["/store",store,..args];
        // All commands target an explicitly named, newly created offline store.
        // The isolated boot manager is for validation, not an EFI system partition.
        return [
            ["/createstore",store],
            Cmd("/create",ram,"/d","Lenovo BIOS Manager WinPE RAM disk","/device"),
            Cmd("/set",ram,"ramdisksdidevice",$"partition={drive}"),
            Cmd("/set",ram,"ramdisksdipath",sdiRelative),
            Cmd("/create",loader,"/d","Lenovo BIOS Manager WinPE","/application","osloader"),
            Cmd("/set",loader,"device",device),
            Cmd("/set",loader,"osdevice",device),
            Cmd("/set",loader,"path",@"\Windows\System32\winload.efi"),
            Cmd("/set",loader,"systemroot",@"\Windows"),
            Cmd("/set",loader,"winpe","yes"),
            Cmd("/set",loader,"detecthal","yes"),
            Cmd("/create","{bootmgr}","/d","Offline WinPE Boot Manager"),
            Cmd("/displayorder",loader),
            Cmd("/default",loader),
            Cmd("/timeout","0"),
            Cmd("/enum","all","/v")
        ];
    }
    public static string[][] BuildOneTimeObjects(string wim,string sdi,Guid loaderId,Guid ramdiskId)
    {
        var (drive,wimRelative)=SplitLocal(wim);
        var (sdiDrive,sdiRelative)=SplitLocal(sdi);
        if(!drive.Equals(sdiDrive,StringComparison.OrdinalIgnoreCase)||
            loaderId==Guid.Empty||ramdiskId==Guid.Empty||loaderId==ramdiskId)
            throw new ArgumentException("Same volume and unique identifiers required.");
        string loader=loaderId.ToString("B"),ram=ramdiskId.ToString("B");
        string device=$"ramdisk=[{drive}]{wimRelative},{ram}";
        return [
            ["/create",ram,"/d",OneTimeRamDescription(ramdiskId),"/device"],
            ["/set",ram,"ramdisksdidevice",$"partition={drive}"],
            ["/set",ram,"ramdisksdipath",sdiRelative],
            ["/create",loader,"/d",OneTimeDescription(loaderId),"/application","osloader"],
            ["/set",loader,"device",device],
            ["/set",loader,"osdevice",device],
            ["/set",loader,"path",@"\Windows\System32\winload.efi"],
            ["/set",loader,"systemroot",@"\Windows"],
            ["/set",loader,"winpe","yes"],
            ["/set",loader,"detecthal","yes"]
        ];
    }
    public static string OneTimeRamDescription(Guid id)=>$"Lenovo BIOS Manager WinPE RAM disk {id:N}";
    public static string OneTimeDescription(Guid id)=>$"Lenovo BIOS Manager One-Time WinPE {id:N}";
    private static (string Drive,string Relative) SplitLocal(string path)
    {
        if(path.Length<4||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            path[3..].Any(c=>char.IsControl(c)||c is ':' or '"' or '[' or ']' or ',' or '/' or '{' or '}' or '<' or '>' or '|' or '*' or '?')||
            path[3..].Split('\\').Any(s=>s.Length==0||s=="."||s==".."||s.EndsWith(' ')||s.EndsWith('.')))
            throw new ArgumentException("Canonical local drive path without special BCD delimiters required.");
        return(path[..2],path[2..]);
    }
}
