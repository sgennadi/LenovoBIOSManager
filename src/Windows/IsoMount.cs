using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

// This lease only opens and attaches ISO media. No VHD/VHDX, disk writes,
// permanent attachment, explicit detach, drive-letter assignment or autorun.
internal sealed class IsoMount : IDisposable
{
    private readonly SafeFileHandle handle;
    private readonly string opticalDevice;
    private readonly string deviceTarget;
    public string Root {get;}
    private IsoMount(SafeFileHandle handle,string opticalDevice,string deviceTarget,string root)
    {
        this.handle=handle;this.opticalDevice=opticalDevice;this.deviceTarget=deviceTarget;Root=root;
    }

    public static IsoMount Open(string iso)
    {
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Run as administrator for ISO preparation.");
        iso=Path.GetFullPath(iso);
        var root=Path.GetPathRoot(iso);
        if(root is null||root.Length!=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\'||
            new DriveInfo(root).DriveType!=DriveType.Fixed||!Path.GetExtension(iso).Equals(".iso",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a local fixed-drive ISO file. For mounted or network media, use the existing media path.");
        var file=new FileInfo(iso);
        if(!file.Exists||file.Length<34816||file.Length%2048!=0||
            (file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Offline|FileAttributes.Compressed))!=0)
            throw new InvalidDataException("Invalid, compressed, encrypted, offline or reparse-point ISO file.");
        for(DirectoryInfo? dir=file.Directory;dir is not null;dir=dir.Parent)
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("ISO path traverses a reparse point.");
        var storage=new Native.StorageType{DeviceId=1,VendorId=new Guid("EC984AEC-A0F9-47E9-901F-71415A66345B")};
        // VIRTUAL_DISK_ACCESS_ATTACH_RO | VIRTUAL_DISK_ACCESS_GET_INFO.
        uint status=Native.OpenVirtualDisk(ref storage,iso,0x00090000,0,IntPtr.Zero,out var raw);
        if(status!=0)throw Error(status,"Open ISO (already mounted images may require Browse mounted media)");
        var lease=new SafeFileHandle(raw,true);
        try
        {
            if(lease.IsInvalid)throw new IOException("Invalid virtual disk handle.");
            var attach=new Native.AttachParameters{Version=1,Reserved=0};
            // READ_ONLY, no PERMANENT_LIFETIME flag. Closing our handle releases
            // our attachment; do not detach pre-existing or external mounts.
            status=Native.AttachVirtualDisk(lease,IntPtr.Zero,1,0,ref attach,IntPtr.Zero);
            if(status!=0)throw Error(status,"Read-only ISO attach");
            var timer=Stopwatch.StartNew();
            while(timer.Elapsed<TimeSpan.FromSeconds(30))
            {
                string? optical=GetOpticalName(lease);
                string? expected=optical is null?null:QueryTarget(optical);
                if(optical is not null&&!string.IsNullOrEmpty(expected))
                {
                    string? drive=IsoMediaPolicy.FindUniqueDrive(expected,OpticalDrives());
                    if(drive is not null&&Directory.Exists(drive))
                        return new(lease,optical,expected,drive);
                }
                Thread.Sleep(250);
            }
            throw new IOException("No unique optical drive letter matching the attached ISO was available. Mount manually and select its root if required.");
        }
        catch{lease.Dispose();throw;}
    }

    public void VerifyMapping()
    {
        if(handle.IsClosed||GetOpticalName(handle)!=opticalDevice||
            !string.Equals(QueryTarget(opticalDevice),deviceTarget,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(QueryTarget(Root[..2]),deviceTarget,StringComparison.OrdinalIgnoreCase))
            throw new IOException("The ISO drive mapping changed. Inspect staging before retrying.");
    }
    public void Dispose()=>handle.Dispose();

    private static string? GetOpticalName(SafeFileHandle disk)
    {
        var path=new StringBuilder(1024);
        uint bytes=(uint)(path.Capacity*sizeof(char));
        return Native.GetVirtualDiskPhysicalPath(disk,ref bytes,path)==0?
            IsoMediaPolicy.OpticalDeviceName(path.ToString()):null;
    }
    private static IEnumerable<(string Root,string Device)> OpticalDrives()
    {
        foreach(var drive in DriveInfo.GetDrives())
        {
            if(drive.DriveType!=DriveType.CDRom)continue;
            string root=drive.Name;
            if(root.Length!=3)continue;
            string? target=QueryTarget(root[..2]);
            if(target is not null)yield return(root,target);
        }
    }
    private static string? QueryTarget(string name)
    {
        var buffer=new char[32768];
        uint count=Native.QueryDosDeviceW(name,buffer,(uint)buffer.Length);
        if(count==0)return null;
        int end=Array.IndexOf(buffer,'\0');
        return end>0?new string(buffer,0,end):null;
    }
    private static Win32Exception Error(uint status,string operation)=>
        new(unchecked((int)status),$"{operation}: {new Win32Exception(unchecked((int)status)).Message} (0x{status:X8}).");

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct StorageType{public uint DeviceId;public Guid VendorId;}
        [StructLayout(LayoutKind.Sequential)]
        internal struct AttachParameters{public uint Version,Reserved;}
        [DllImport("virtdisk.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        internal static extern uint OpenVirtualDisk(ref StorageType storage,string path,uint access,uint flags,IntPtr parameters,out IntPtr handle);
        [DllImport("virtdisk.dll",ExactSpelling=true)]
        internal static extern uint AttachVirtualDisk(SafeFileHandle handle,IntPtr securityDescriptor,uint flags,uint providerFlags,ref AttachParameters parameters,IntPtr overlapped);
        [DllImport("virtdisk.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        internal static extern uint GetVirtualDiskPhysicalPath(SafeFileHandle handle,ref uint bytes,StringBuilder path);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        internal static extern uint QueryDosDeviceW(string device,[Out] char[] target,uint max);
    }
}
