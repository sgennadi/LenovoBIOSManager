using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class WimPreflight
{
    public static WimReadinessReport Inspect(string directory)
    {
        var checks=new List<ReadinessCheck>();
        void Add(string name,bool passed,string detail)=>checks.Add(new(name,passed,detail));
        if(!WmiProvider.IsAdministrator())
        {
            Add("Elevation",false,"Run as administrator for read-only firmware, BCD and volume diagnostics.");
            return new(checks.ToArray());
        }
        try
        {
            directory=Path.GetFullPath(directory);
            string root=Path.GetPathRoot(directory)??throw new InvalidDataException("Missing volume.");
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
                throw new InvalidDataException("A local fixed drive letter is required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A local fixed NTFS volume is required.");
            for(DirectoryInfo? p=new(directory);p is not null;p=p.Parent)
                if(!p.Exists||(p.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Staging directory missing or traverses a reparse point.");
            Add("Staging volume",true,root+" fixed NTFS; ACL trust is not validated by this check.");
            string manifestPath=FilePath("manifest.json"),wimPath=FilePath("boot.wim"),
                sdiPath=FilePath("boot.sdi"),storePath=FilePath("Offline.bcd");
            PreparedWimManifest manifest;
            using(var stream=File.OpenRead(manifestPath))
            {
                if(stream.Length==0||stream.Length>4L*1024*1024)throw new InvalidDataException("Invalid manifest size.");
                manifest=JsonSerializer.Deserialize<PreparedWimManifest>(stream,Codec.Json)
                    ??throw new InvalidDataException("Missing manifest.");
            }
            if(!WimReadiness.ValidManifest(manifest))throw new InvalidDataException("Invalid preparation manifest.");
            Add("Manifest",true,"Schema and generated identifiers recognized. Manifest is not signed.");
            using var wim=File.OpenRead(wimPath);
            using var sdi=File.OpenRead(sdiPath);
            ulong recommended=WimReadiness.SuggestedRam(wim.Length,sdi.Length);
            bool wimMatch=string.Equals(Convert.ToHexString(SHA256.HashData(wim)),manifest.WimSha256,StringComparison.OrdinalIgnoreCase);
            bool sdiMatch=string.Equals(Convert.ToHexString(SHA256.HashData(sdi)),manifest.SdiSha256,StringComparison.OrdinalIgnoreCase);
            Add("WIM SHA-256",wimMatch,wimMatch?"Matches staging manifest.":"Image changed or manifest mismatch.");
            Add("SDI SHA-256",sdiMatch,sdiMatch?"Matches staging manifest.":"SDI changed or manifest mismatch.");
            sdi.Position=0;byte[] header=new byte[8];sdi.ReadExactly(header);
            Add("SDI header",WimMetadata.IsSdiHeader(header),"Recognized header required; not a full SDI validation.");
            var metadata=WimReader.Inspect(wimPath);
            Add("WinPE metadata",metadata.Eligible,$"Boot index: {metadata.BootIndex}; {string.Join(" ",metadata.Warnings)}");
            var offline=BcdBootStateReader.Read(storePath);
            bool offlineOk=WimReadiness.BcdBlockReason(offline) is null&&offline.DefaultEntry==manifest.LoaderId&&
                offline.DisplayOrder.SequenceEqual(new[]{manifest.LoaderId});
            Add("Offline BCD",offlineOk,offlineOk?"Expected isolated loader is the sole default/display entry.":
                "Offline BCD manager differs from manifest or could not be inspected.");
            var firmware=FirmwareBootReader.Read();
            string? firmwareBlock=WimReadiness.FirmwareBlockReason(firmware);
            Add("UEFI state",firmwareBlock is null,firmwareBlock??"No pending firmware BootNext reported.");
            var system=BcdBootStateReader.ReadSystem();
            string? systemBlock=WimReadiness.BcdBlockReason(system);
            Add("System BCD",systemBlock is null,systemBlock??"No pending or persistent Windows boot sequence reported.");
            var staging=ReadEncryption(root[..2]);
            Add("Staging encryption",staging.FullyDecrypted,staging.Note);
            string osRoot=Path.GetPathRoot(Environment.SystemDirectory)??"";
            var os=osRoot.Equals(root,StringComparison.OrdinalIgnoreCase)?staging:
                osRoot.Length==3?ReadEncryption(osRoot[..2]):new EncryptionReadiness(false,null,null,"OS volume unknown.");
            Add("OS volume encryption",os.FullyDecrypted,os.Note);
            var memory=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};
            bool read=GlobalMemoryStatusEx(ref memory);
            Add("Physical RAM",read&&memory.TotalPhysical>=recommended,read?
                $"Usable physical RAM: {memory.TotalPhysical/1073741824.0:F1} GiB; conservative preview target: {recommended/1073741824.0:F1} GiB.":
                "RAM status unavailable.");
            return new(checks.ToArray());

            string FilePath(string name)
            {
                string path=Path.Combine(directory,name);
                var f=new FileInfo(path);
                if(!f.Exists||f.Length==0||(f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Offline))!=0)
                    throw new InvalidDataException($"Invalid, missing, encrypted or offline staged file: {name}.");
                return path;
            }
        }
        catch(Exception ex)
        {
            Add("Inspection completed",false,$"{ex.GetType().Name}: {ex.Message}");
            return new(checks.ToArray());
        }
    }

    internal static EncryptionReadiness ReadEncryption(string drive)
    {
        EncryptionReadiness Unknown(string reason)=>new(false,null,null,$"{drive}: {reason}");
        if(drive.Length!=2||drive[1]!=':'||!char.IsAsciiLetter(drive[0]))return Unknown("Invalid drive.");
        try
        {
            var scope=new ManagementScope(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                new ConnectionOptions{Authentication=AuthenticationLevel.PacketPrivacy});
            using var query=new ManagementObjectSearcher(scope,new ObjectQuery(
                $"SELECT * FROM Win32_EncryptableVolume WHERE DriveLetter='{drive}'"),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(20)});
            using var rows=query.Get();
            if(rows.Count!=1)return Unknown("Encryption provider did not return one volume.");
            foreach(ManagementObject volume in rows)
            {
                using(volume)
                {
                    using var protect=volume.InvokeMethod("GetProtectionStatus",null,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(20)});
                    using var input=volume.GetMethodParameters("GetConversionStatus");
                    input["PrecisionFactor"]=0u;
                    using var conversion=volume.InvokeMethod("GetConversionStatus",input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(20)});
                    if(protect is null||conversion is null||
                        protect["ReturnValue"] is not uint pResult||pResult!=0||
                        conversion["ReturnValue"] is not uint cResult||cResult!=0||
                        protect["ProtectionStatus"] is not uint p||p>2||
                        conversion["ConversionStatus"] is not uint c||c>5)
                        return Unknown("BitLocker query failed or returned unknown data.");
                    return new(true,p,c,$"{drive}: protection={p}, conversion={c}. "+
                        (p==0&&c==0?"Provider reports fully decrypted and protection off.":"Not eligible for the conservative live-boot pilot."));
                }
            }
        }
        catch(Exception ex){return Unknown(ex.GetType().Name+": "+ex.Message);}
        return Unknown("Volume not found.");
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length,MemoryLoad;
        public ulong TotalPhysical,AvailablePhysical,TotalPageFile,AvailablePageFile,
            TotalVirtual,AvailableVirtual,AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
