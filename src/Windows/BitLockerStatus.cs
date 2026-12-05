using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class BitLockerStatus
{
    public static VolumeProtection ReadSystemVolume()
    {
        try
        {
            string? drive=Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
            if(drive is null||drive.Length!=2||drive[1]!=':'||!char.IsAsciiLetter(drive[0]))return VolumeProtection.Unknown;
            var scope=new ManagementScope(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                new ConnectionOptions{Authentication=AuthenticationLevel.PacketPrivacy});
            using var searcher=new ManagementObjectSearcher(scope,new ObjectQuery(
                $"SELECT * FROM Win32_EncryptableVolume WHERE DriveLetter='{drive}'"),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(20)});
            using var rows=searcher.Get();
            if(rows.Count!=1)return VolumeProtection.Unknown;
            foreach(ManagementObject volume in rows)
            {
                using(volume)
                using(var output=volume.InvokeMethod("GetProtectionStatus",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(20)}))
                {
                    if(output is null||output["ReturnValue"] is not uint result||result!=0||
                        output["ProtectionStatus"] is not uint protection)return VolumeProtection.Unknown;
                    return protection switch {0=>VolumeProtection.Off,1=>VolumeProtection.On,_=>VolumeProtection.Unknown};
                }
            }
        }
        catch(Exception){return VolumeProtection.Unknown;}
        return VolumeProtection.Unknown;
    }
}
