using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

internal static class FirmwareBootObservationReader
{
    private static string[] ReadOne(string query,params string[] properties)
    {
        using var search=new ManagementObjectSearcher(@"root\cimv2",query);
        search.Options.Timeout=TimeSpan.FromSeconds(20);
        using var rows=search.Get();
        if(rows.Count!=1)throw new InvalidDataException("Ambiguous CIM inventory.");
        foreach(ManagementObject row in rows)
        {
            using(row)
                return properties.Select(p=>Convert.ToString(row[p],System.Globalization.CultureInfo.InvariantCulture)??"").ToArray();
        }
        throw new InvalidDataException("CIM inventory unavailable.");
    }

    internal static FirmwareBootObservation Read()
    {
        var system=ReadOne("SELECT Manufacturer, Model FROM Win32_ComputerSystem","Manufacturer","Model");
        var product=ReadOne("SELECT Name, UUID FROM Win32_ComputerSystemProduct","Name","UUID");
        string? mt=FirmwareCatalog.MachineType(system[1]);
        if(!system[0].Trim().Equals("LENOVO",StringComparison.OrdinalIgnoreCase)||mt is null||
            FirmwareCatalog.MachineType(product[0])!=mt)
            throw new InvalidDataException("Local Lenovo machine type unavailable or inconsistent.");
        string fingerprint=FirmwareVerification.DeviceFingerprint(product[1])??
            throw new InvalidDataException("SMBIOS UUID unavailable or placeholder.");
        string bios=ReadOne("SELECT SMBIOSBIOSVersion FROM Win32_BIOS","SMBIOSBIOSVersion")[0];
        string raw=ReadOne("SELECT LastBootUpTime FROM Win32_OperatingSystem","LastBootUpTime")[0];
        if(raw.Length!=25||raw.Contains('*'))throw new InvalidDataException("Complete Windows boot timestamp required.");
        var boot=new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(raw)).ToUniversalTime();
        var observed=new FirmwareBootObservation(mt,bios,fingerprint,boot,DateTimeOffset.UtcNow);
        if(!FirmwareVerification.ValidObservation(observed))throw new InvalidDataException("Invalid boot or BIOS observation.");
        return observed;
    }
}
