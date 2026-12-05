using System.ComponentModel;
using System.Runtime.InteropServices;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class WimReader
{
    public static WimReport Inspect(string path)
    {
        path=Path.GetFullPath(path);
        if(!Path.GetExtension(path).Equals(".wim",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a .wim file.");
        long size=new FileInfo(path).Length;
        // Query only: do not mount, apply, modify or execute the image.
        IntPtr handle=Native.WIMCreateFile(path,0,3,0,0,out _);
        if(handle==IntPtr.Zero||handle==new IntPtr(-1))throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            if(!Native.WIMGetAttributes(handle,out var info,(uint)Marshal.SizeOf<Native.WimInfo>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            IntPtr data=IntPtr.Zero;
            try
            {
                if(!Native.WIMGetImageInformation(handle,out data,out uint bytes))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                if(data==IntPtr.Zero||bytes==0||bytes%2!=0||bytes>8*1024*1024)
                    throw new InvalidDataException("WIM XML data is missing or excessive.");
                string xml=Marshal.PtrToStringUni(data,(int)bytes/2)??"";
                var images=WimMetadata.Parse(xml);
                var warnings=new List<string>();
                if(info.ImageCount!=(uint)images.Length)warnings.Add("WIM header/XML image count mismatch.");
                if(info.BootIndex==0||info.BootIndex>info.ImageCount)warnings.Add("No valid bootable image index.");
                if(info.PartNumber!=1||info.TotalParts!=1)warnings.Add("Split WIM is not supported.");
                var boot=images.SingleOrDefault(i=>i.Index==info.BootIndex);
                if(boot is null||boot.Architecture!="9"||boot.InstallationType!="WindowsPE")
                    warnings.Add("Boot index does not explicitly report AMD64 WindowsPE metadata.");
                if(size<=0||size>8L*1024*1024*1024)warnings.Add("WIM size outside preview limit (8 GiB).");
                return new(info.ImageCount,info.BootIndex,info.PartNumber,info.TotalParts,size,images,warnings.ToArray());
            }
            finally{if(data!=IntPtr.Zero)Native.LocalFree(data);}
        }
        finally{Native.WIMCloseHandle(handle);}
    }
    private static class Native
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        internal struct WimInfo
        {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Path;
            public Guid Guid;
            public uint ImageCount,CompressionType;
            public ushort PartNumber,TotalParts;
            public uint BootIndex,Attributes,Flags;
        }
        [DllImport("wimgapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        internal static extern IntPtr WIMCreateFile(string path,uint access,uint disposition,uint flags,uint compression,out uint result);
        [DllImport("wimgapi.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WIMGetAttributes(IntPtr handle,out WimInfo info,uint length);
        [DllImport("wimgapi.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WIMGetImageInformation(IntPtr handle,out IntPtr info,out uint length);
        [DllImport("wimgapi.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WIMCloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        internal static extern IntPtr LocalFree(IntPtr pointer);
    }
}
