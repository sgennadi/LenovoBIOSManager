using System.Management;
using System.Text.RegularExpressions;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

internal static class BcdGraphReader
{
    private static readonly Regex GuidPattern=new(
        @"(?i)(?<![0-9a-f])[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?![0-9a-f])",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    internal static BcdGraph Read(string? store)
    {
        var objects=new List<BcdGraphObject>();
        try
        {
            string file=string.IsNullOrEmpty(store)?"":Path.GetFullPath(store);
            var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate,EnablePrivileges=true});
            string escaped=file.Replace("\\","\\\\").Replace("\"","\\\"");
            using var instance=new ManagementObject(scope,new ManagementPath($"BcdStore.FilePath=\"{escaped}\""),null);
            instance.Get();
            using var input=instance.GetMethodParameters("EnumerateObjects");
            input["Type"]=0u;
            using var output=instance.InvokeMethod("EnumerateObjects",input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
            if(output is null||output["ReturnValue"] is not bool ok||!ok||
                output["Objects"] is not Array rows||rows.Length==0||rows.Length>2048)
                throw new InvalidDataException("Could not enumerate all BCD objects.");
            foreach(object? row in rows)
            {
                if(row is not ManagementBaseObject item)throw new InvalidDataException("Invalid BCD object.");
                using(item)
                {
                    Guid id=ParseId(item["Id"]);
                    if(item["Type"] is not uint type||objects.Any(o=>o.Id==id))
                        throw new InvalidDataException("Invalid or duplicate BCD object type/identifier.");
                    using var obj=new ManagementObject(scope,new ManagementPath(
                        $"BcdObject.Id=\"{id:B}\",StoreFilePath=\"{escaped}\""),null);
                    obj.Get();
                    using var elements=obj.InvokeMethod("EnumerateElements",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                    if(elements is null||elements["ReturnValue"] is not bool success||!success||
                        elements["Elements"] is not Array values||values.Length>4096)
                        throw new InvalidDataException($"Elements unavailable for {id:B}.");
                    using var types=obj.InvokeMethod("EnumerateElementTypes",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                    if(types is null||types["ReturnValue"] is not bool typeSuccess||!typeSuccess||
                        types["Types"] is not uint[] expectedTypes)
                        throw new InvalidDataException($"Element type inventory unavailable for {id:B}.");
                    var observed=new HashSet<uint>();
                    var references=new HashSet<Guid>();
                    string? description=null,path=null;
                    foreach(object? value in values)
                    {
                        if(value is not ManagementBaseObject element)throw new InvalidDataException("Invalid BCD element.");
                        using(element)
                        {
                            if(element["Type"] is not uint kind||!observed.Add(kind))
                                throw new InvalidDataException("Invalid or duplicate element type.");
                            switch((kind>>24)&15u)
                            {
                                case 1:
                                    if(element["Device"] is not ManagementBaseObject device)
                                        throw new InvalidDataException("Unreadable device element.");
                                    using(device)ReadDevice(device,references,0);
                                    break;
                                case 2:
                                    if(element["String"] is not string str||str.Length>65536)
                                        throw new InvalidDataException("Unreadable BCD string.");
                                    if(kind==0x12000004u)description=str;
                                    else if(kind==0x12000002u)path=str;
                                    // Conservatively count GUIDs in free-text/custom strings too.
                                    foreach(Match m in GuidPattern.Matches(str))
                                        if(Guid.TryParse(m.Value,out var refId)&&refId!=Guid.Empty&&refId!=id)
                                            references.Add(refId);
                                    break;
                                case 3: references.Add(ParseId(element["Id"]));break;
                                case 4:
                                    if(element["Ids"] is not string[] ids||ids.Length>4096)
                                        throw new InvalidDataException("Unreadable BCD reference list.");
                                    foreach(var valueId in ids)references.Add(ParseId(valueId));
                                    break;
                                case 5:case 6:case 7:break;
                                default:throw new InvalidDataException($"Unknown BCD element format 0x{kind:X8}.");
                            }
                        }
                    }
                    if(expectedTypes.Length!=observed.Count||!observed.SetEquals(expectedTypes))
                        throw new InvalidDataException("BCD element enumeration is incomplete.");
                    objects.Add(new(id,type,description,path,references.OrderBy(x=>x).ToArray()));
                }
            }
            return new(true,objects.OrderBy(o=>o.Id).ToArray(),[]);
        }
        catch(Exception ex){return new(false,objects.ToArray(),[$"{ex.GetType().Name}: {ex.Message}"]);}
    }
    private static Guid ParseId(object? value)=>
        value is string text&&Guid.TryParse(text,out Guid id)&&id!=Guid.Empty?id:
            throw new InvalidDataException("Malformed BCD GUID.");
    private static void ReadDevice(ManagementBaseObject device,HashSet<Guid> references,int depth)
    {
        if(depth>12||device["DeviceType"] is not uint type||type is <1 or >8||type==5)
            throw new InvalidDataException("Unknown device type or excessive nesting.");
        if(device["AdditionalOptions"] is not string options)
            throw new InvalidDataException("Unreadable device options.");
        if(options.Length!=0)references.Add(ParseId(options));
        bool parentFound=false;
        foreach(PropertyData p in device.Properties)
        {
            if(p.Name=="AdditionalOptions"||p.Name=="DeviceType")continue;
            if(p.Value is ManagementBaseObject nested)
            {
                if(p.Name=="Parent")parentFound=true;
                using(nested)ReadDevice(nested,references,depth+1);
            }
            else if(p.Value is Array array&&array.Cast<object?>().Any(x=>x is ManagementBaseObject))
                throw new InvalidDataException("Unknown embedded device array.");
            else if(p.Value is string value)
            {
                if(value.Length>65536)throw new InvalidDataException("Oversized device property.");
                foreach(Match m in GuidPattern.Matches(value))
                    if(Guid.TryParse(m.Value,out Guid id)&&id!=Guid.Empty)references.Add(id);
            }
        }
        if((type==3||type==4)&&!parentFound)throw new InvalidDataException("File/RAM disk parent device unavailable.");
    }
}
