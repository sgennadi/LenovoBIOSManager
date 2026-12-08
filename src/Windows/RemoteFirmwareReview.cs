using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class RemoteBiosInventory
{
    public static FleetFirmwareDevice ReadFirmwareDevice(string target)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target))
            return new(target,"Unavailable","Explicit domain FQDN required.");
        try{return ReadFirmwareDeviceCore(Scope(target,@"root\cimv2"),target);}
        catch(Exception ex){return new(target,"Unavailable","Remote inventory failed ("+ex.GetType().Name+"). Check Kerberos and WMI access.");}
    }

    public static FleetFirmwareDevice ReadLocalFirmwareDevice()
    {
        try{return ReadFirmwareDeviceCore(new ManagementScope(@"root\cimv2"),null);}
        catch(Exception ex){return new("","Unavailable","Local inventory failed ("+ex.GetType().Name+").");}
    }

    private static FleetFirmwareDevice ReadFirmwareDeviceCore(ManagementScope cim,string? expected)
    {
            var identity=Read(cim,"SELECT Manufacturer,Model,DNSHostName,Domain,PartOfDomain FROM Win32_ComputerSystem",1,
                x=>(Manufacturer:Text(x,"Manufacturer"),Model:Text(x,"Model"),Host:Text(x,"DNSHostName"),
                    Domain:Text(x,"Domain"),Joined:Text(x,"PartOfDomain").Equals("True",StringComparison.OrdinalIgnoreCase))).Single();
            string target=expected??(DirectoryInventoryPolicy.ValidLabel(identity.Host)?identity.Host+"."+identity.Domain:identity.Host).ToLowerInvariant();
            if(!DirectoryInventoryPolicy.IdentityMatches(target,identity.Host,identity.Domain,identity.Joined))
                return new(target,"IdentityMismatch","Windows domain identity differs.");
            if(string.IsNullOrWhiteSpace(identity.Manufacturer))
                return new(target,"Unavailable","Manufacturer unavailable.");
            if(!identity.Manufacturer.Trim().Equals("LENOVO",StringComparison.OrdinalIgnoreCase))
                return new(target,"NotLenovo","Not identified as Lenovo.",identity.Model);
            var product=Read(cim,"SELECT Name,UUID FROM Win32_ComputerSystemProduct",1,
                x=>(Name:Text(x,"Name"),Uuid:Text(x,"UUID"))).Single();
            string? mt=FirmwareCatalog.MachineType(product.Name);
            string bios=Read(cim,"SELECT SMBIOSBIOSVersion FROM Win32_BIOS",1,x=>Text(x,"SMBIOSBIOSVersion")).Single();
            if(mt is null||mt!=FirmwareCatalog.MachineType(identity.Model)||string.IsNullOrWhiteSpace(bios)||bios=="Unknown")
                return new(target,"Unavailable","Machine type disagreement or missing BIOS revision.",identity.Model,BiosVersion:bios);
            var os=Read(cim,"SELECT Version,ProductType,BuildNumber,LastBootUpTime FROM Win32_OperatingSystem",1,
                x=>(Version:Text(x,"Version"),Type:Text(x,"ProductType"),Build:Text(x,"BuildNumber"),Boot:Text(x,"LastBootUpTime"))).Single();
            string? windows=FleetFirmwareReview.WindowsClientVersion(os.Version,os.Type,os.Build);
            if(windows is null)
                return new(target,"UnsupportedOS","Verified Windows 10/11 client catalog identity required.",identity.Model,mt,BiosVersion:bios);
            FirmwareBootObservation? observation=null;
            try
            {
                string? fingerprint=FirmwareVerification.DeviceFingerprint(product.Uuid);
                if(fingerprint is not null&&os.Boot.Length==25&&!os.Boot.Contains('*'))
                {
                    var boot=new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(os.Boot)).ToUniversalTime();
                    var candidate=new FirmwareBootObservation(mt,bios,fingerprint,boot,DateTimeOffset.UtcNow);
                    if(FirmwareVerification.ValidObservation(candidate))observation=candidate;
                }
            }
            catch(ArgumentException){} // Ordinary catalog review remains usable; queue requires a complete boot observation.
            catch(System.Management.ManagementException){}
            return new(target,"Complete","Read-only CIM observation; no BIOS method invoked.",identity.Model,mt,windows,bios,observation);
    }
}

public static class FleetFirmwareUpdates
{
    public static Task<FleetFirmwareReviewReport> ReviewAsync(IEnumerable<string> targets,int parallelism=4,
        CancellationToken cancellation=default)=>
        FleetFirmwareReview.RunAsync(targets,RemoteBiosInventory.ReadFirmwareDevice,
            (mt,os,token)=>FirmwareUpdates.CheckAsync(mt,os,"Unknown",token),parallelism,cancellation);
}
