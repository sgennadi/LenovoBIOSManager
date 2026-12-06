using System.Runtime.InteropServices;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class FirmwarePreflight
{
    public static FirmwareReadinessReport Inspect()
    {
        var checks=new List<FirmwareDiagnostic>();
        void Observe(string name,Func<FirmwareDiagnostic> read)
        {
            try{checks.Add(read());}
            catch(Exception ex){checks.Add(new(name,"Blocked","Diagnostic unavailable ("+ex.GetType().Name+")."));}
        }
        bool thinkPad=false;
        Observe("Hardware",()=>{
            var i=new WmiProvider().Scan();
            if(!i.IsLenovo||FirmwareCatalog.MachineType(i.Model) is null||string.IsNullOrWhiteSpace(i.BiosVersion)||i.BiosVersion=="Unknown")
                return new("Hardware","Blocked","Lenovo model and installed BIOS not reliably detected.");
            thinkPad=FirmwareReadiness.IsThinkPad(i.ProductName,i.SystemFamily);
            return new("Hardware",i.Warnings.Length==0?"Observed":"Review",$"{i.Model} | BIOS {i.BiosVersion}; inventory warnings: {i.Warnings.Length}. No package applicability established.");
        });
        Observe("Power",()=>{
            bool ok=GetSystemPowerStatus(out var status);
            return FirmwareReadiness.Power(ok,status.Ac,status.Battery,status.Percentage,thinkPad);
        });
        Observe("BitLocker",()=>{
            string drive=Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\')??"";
            return FirmwareReadiness.Encryption(WimPreflight.ReadEncryption(drive));
        });
        Observe("Pending restart",ReadRestartIndicators);
        Observe("UEFI",()=>{
            var report=FirmwareBootReader.Read();
            var reason=WimReadiness.FirmwareBlockReason(report);
            return reason is not null?new("UEFI","Blocked",reason):
                new("UEFI","Observed",$"Secure Boot: {report.SecureBoot}; Setup Mode: {report.SetupMode}; no pending BootNext.");
        });
        Observe("Windows boot manager",()=>{
            var reason=WimReadiness.BcdBlockReason(BcdBootStateReader.ReadSystem());
            return reason is not null?new("Windows boot manager","Blocked",reason):
                new("Windows boot manager","Observed","No pending or persistent Windows BootSequence reported.");
        });
        checks.Add(new("Vendor prerequisites","Review",
            "Verify exact package, publisher, model applicability, version ordering, prerequisites, power requirements, recovery policy and local authorization. No installer is launched."));
        return new(DateTimeOffset.UtcNow,checks.ToArray());
    }
    private static FirmwareDiagnostic ReadRestartIndicators()
    {
        using var hklm=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        var indicators=new List<string>();
        bool Present(string path)
        {using var key=hklm.OpenSubKey(path,false);return key is not null;}
        if(Present(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))indicators.Add("CBS RebootPending");
        if(Present(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))indicators.Add("Windows Update RebootRequired");
        using var session=hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager",false);
        if(session is null)return FirmwareReadiness.Reboot(false,indicators.ToArray());
        foreach(string name in new[]{"PendingFileRenameOperations","PendingFileRenameOperations2"})
        {
            var value=session.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(value is string[] rows&&rows.Length>0)indicators.Add(name);
            else if(value is not null&&value is not string[])return FirmwareReadiness.Reboot(false,indicators.ToArray());
        }
        return FirmwareReadiness.Reboot(true,indicators.ToArray());
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Ac,Battery,Percentage,SystemStatus;
        public uint LifeTime,FullLifeTime;
    }
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
