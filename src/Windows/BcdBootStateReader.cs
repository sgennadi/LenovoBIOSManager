using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class BcdBootStateReader
{
    private static readonly Guid BootManager=new("9dea862c-5cdd-4e70-acc1-f32b344d4795");
    private const uint DisplayOrder=0x24000001, BootSequence=0x24000002,
        DefaultObject=0x23000003, PersistBootSequence=0x26000031;
    private static BcdBootState Unknown(string reason)=>new(false,null,[],[],false,[reason]);

    public static BcdBootState ReadSystem()=>Read("");

    internal static BcdEntryIdentity ReadIdentity(string? storePath,Guid id)
    {
        BcdEntryIdentity Unknown(string reason)=>new(id,false,null,null,reason);
        if(!WmiProvider.IsAdministrator()||id==Guid.Empty)return Unknown("Elevation or identifier required.");
        try
        {
            string full=string.IsNullOrEmpty(storePath)?"":Path.GetFullPath(storePath);
            string escaped=full.Replace("\\","\\\\").Replace("\"","\\\"");
            var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate,EnablePrivileges=true});
            using var obj=new ManagementObject(scope,
                new ManagementPath($"BcdObject.Id=\"{id:B}\",StoreFilePath=\"{escaped}\""),null);
            obj.Get();
            using var result=obj.InvokeMethod("EnumerateElements",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
            if(result is null||result["ReturnValue"] is not bool ok||!ok||result["Elements"] is not Array elements)
                return Unknown("Entry elements unavailable.");
            string? description=null,path=null;
            foreach(object? item in elements)
            {
                if(item is not ManagementBaseObject element)return Unknown("Unexpected entry element.");
                using(element)
                {
                    if(element["Type"] is not uint type)return Unknown("Entry element type unavailable.");
                    if(type is not (0x12000004u or 0x12000002u))continue;
                    if(element["String"] is not string value)return Unknown("Entry string unavailable.");
                    if(type==0x12000004u)
                    {
                        if(description is not null)return Unknown("Duplicate description.");
                        description=value;
                    }
                    else
                    {
                        if(path is not null)return Unknown("Duplicate application path.");
                        path=value;
                    }
                }
            }
            return description is not null&&path is not null?
                new(id,true,description,path,"Exact BCD strings read through WMI."):
                Unknown("Required description or application path missing.");
        }
        catch(Exception ex){return Unknown($"{ex.GetType().Name}: {ex.Message}");}
    }

    // Only read operations on a system or explicit offline BCD object.
    internal static BcdBootState Read(string storePath)
    {
        if(!WmiProvider.IsAdministrator())return Unknown("Elevation required.");
        try
        {
            if(storePath.Length!=0)storePath=Path.GetFullPath(storePath);
            string escaped=storePath.Replace("\\","\\\\").Replace("\"","\\\"");
            var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate,EnablePrivileges=true});
            var path=new ManagementPath($"BcdObject.Id=\"{BootManager:B}\",StoreFilePath=\"{escaped}\"");
            using var manager=new ManagementObject(scope,path,null);
            manager.Get();
            using var output=manager.InvokeMethod("EnumerateElements",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
            if(output is null||output["ReturnValue"] is not bool success||!success||
                output["Elements"] is not Array elements)
                return Unknown("BCD enumeration did not return a complete result.");
            Guid? defaultId=null;Guid[] display=[],next=[];bool persist=false;
            var seen=new HashSet<uint>();
            foreach(object? item in elements)
            {
                if(item is not ManagementBaseObject element)return Unknown("Unexpected BCD element object.");
                using(element)
                {
                    if(element["Type"] is not uint type)return Unknown("Unexpected BCD element type.");
                    if(type is not (DisplayOrder or BootSequence or DefaultObject or PersistBootSequence))continue;
                    if(!seen.Add(type))return Unknown("Duplicate BCD boot manager element.");
                    if(type==DefaultObject)
                    {
                        if(element["Id"] is not string value||!Guid.TryParse(value,out var id)||id==Guid.Empty)
                            return Unknown("Malformed default BCD identifier.");
                        defaultId=id;
                    }
                    else if(type==PersistBootSequence)
                    {
                        if(element["Boolean"] is not bool value)return Unknown("Invalid persistent sequence flag.");
                        persist=value;
                    }
                    else
                    {
                        if(element["Ids"] is not string[] ids||ids.Length>1024)
                            return Unknown("Invalid BCD object list.");
                        var parsed=new List<Guid>();
                        foreach(var value in ids)
                        {
                            if(!Guid.TryParse(value,out var id)||id==Guid.Empty||parsed.Contains(id))
                                return Unknown("Malformed or duplicate BCD list identifier.");
                            parsed.Add(id);
                        }
                        if(type==DisplayOrder)display=parsed.ToArray();else next=parsed.ToArray();
                    }
                }
            }
            return new(true,defaultId,display,next,persist,[]);
        }
        catch(Exception ex){return Unknown($"{ex.GetType().Name}: {ex.Message}");}
    }
}
