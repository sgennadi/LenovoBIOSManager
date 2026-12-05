using System.Buffers.Binary;
using System.Text;

namespace LenovoBiosManager.Core;

public sealed record FirmwareBootEntry(ushort Number, string Description, uint Attributes,
    string[] PathKinds, bool Valid, string Note)
{
    public string Id => $"Boot{Number:X4}";
    public bool Active => (Attributes & 1u) != 0;
    public bool Hidden => (Attributes & 8u) != 0;
}
public sealed record FirmwareBootInventory(string FirmwareType, string Access,
    ushort[] BootOrder, ushort? BootCurrent, ushort? BootNext,
    bool? SecureBoot, bool? SetupMode, FirmwareBootEntry[] Entries, string[] Warnings)
{
    public string CurrentId => BootCurrent is ushort n ? $"Boot{n:X4}" : "Not reported";
    public string NextId => BootNext is ushort n ? $"Boot{n:X4}" : "Not reported / not scheduled";
}
public static class EfiBootCodec
{
    private static readonly UnicodeEncoding StrictUtf16 = new(false,false,true);
    public static ushort[] ParseOrder(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length % 2 != 0 || data.Length > 512)
            throw new InvalidDataException("BootOrder length is invalid or exceeds the 256-entry preview limit.");
        var order = new ushort[data.Length/2];
        for (int i=0;i<order.Length;i++) order[i]=BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(i*2,2));
        if (order.Distinct().Count()!=order.Length)
            throw new InvalidDataException("BootOrder contains duplicate identifiers.");
        return order;
    }
    public static ushort ParseNumber(ReadOnlySpan<byte> data)
    {
        if (data.Length!=2) throw new InvalidDataException("Expected a two-byte boot identifier.");
        return BinaryPrimitives.ReadUInt16LittleEndian(data);
    }
    public static bool ParseFlag(ReadOnlySpan<byte> data)
    {
        if (data.Length!=1 || data[0]>1) throw new InvalidDataException("Invalid UEFI boolean.");
        return data[0]==1;
    }
    public static FirmwareBootEntry ParseOption(ushort number,ReadOnlySpan<byte> data)
    {
        FirmwareBootEntry Invalid(string reason) => new(number,"(unreadable entry)",0,[],false,reason);
        if(data.Length<8) return Invalid("Truncated EFI_LOAD_OPTION.");
        uint attrs=BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        int pathLength=BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4,2));
        int terminator=6;
        while(terminator+1<data.Length && (data[terminator]!=0||data[terminator+1]!=0)) terminator+=2;
        if(terminator+1>=data.Length) return Invalid("Missing UTF-16 description terminator.");
        string description;
        try { description=StrictUtf16.GetString(data.Slice(6,terminator-6)); }
        catch(DecoderFallbackException) { return Invalid("Malformed UTF-16 description."); }
        if(description.Any(char.IsControl)) return Invalid("Description contains control characters.");
        if(description.Length>512) return Invalid("Description exceeds preview limit.");
        int start=terminator+2;
        if(pathLength>data.Length-start) return Invalid("Device path exceeds variable length.");
        var kinds=new HashSet<string>(StringComparer.Ordinal);
        if(pathLength==0)
            return new(number,description,attrs,["No device path"],false,"No device path reported; type unknown.");
        int end=start+pathLength, pos=start;
        bool ended=false;
        int nodes=0;
        while(pos<end)
        {
            if(++nodes>1024 || end-pos<4) return Invalid("Truncated or excessive device path nodes.");
            byte type=data[pos], subtype=data[pos+1];
            int length=BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos+2,2));
            if(length<4 || length>end-pos) return Invalid("Malformed device path node length.");
            if(type==0x7f)
            {
                if(length!=4 || (subtype!=1&&subtype!=0xff)) return Invalid("Invalid device path end node.");
                if(subtype==0xff)
                {
                    ended=true;
                    // FilePathList may contain additional complete device paths.
                    if(pos+length<end) ended=false;
                }
            }
            else
            {
                ended=false;
                string? kind=(type,subtype) switch
                {
                    (3,11) when length==37 => "Network MAC",
                    (3,12) when length==19 || length==27 => "IPv4",
                    (3,13) when length==43 || length==60 => "IPv6",
                    (3,24) when length>=4 => "URI",
                    (3,5) when length==6 => "USB",
                    (3,15) when length==11 => "USB class",
                    (3,16) when length>=10 => "USB WWID",
                    (3,23) when length==16 => "NVMe",
                    (3,18) when length==10 => "SATA",
                    (4,1) when length==42 => "Disk partition",
                    (4,2) when length==24 => "CD/DVD",
                    (4,4) when length>=6 && length%2==0 => "EFI file path",
                    (5,1) => "Legacy BBS",
                    _ => null
                };
                if(kind is not null) kinds.Add(kind);
            }
            pos+=length;
        }
        if(!ended) return Invalid("Device path lacks End Entire node.");
        // OptionalData is deliberately not exposed: it may contain sensitive arguments.
        return new(number,description,attrs,kinds.Count==0?["Unknown/vendor-specific"]:kinds.ToArray(),true,
            "Path markers only; device presence, network protocol and bootability are not verified.");
    }
}
