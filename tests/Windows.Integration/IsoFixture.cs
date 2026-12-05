using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using LenovoBiosManager.Windows;

internal static class IsoFixture
{
    public static async Task TestAsync(string sourceWim,string directory)
    {
        string tree=Path.Combine(directory,"iso-source");
        Directory.CreateDirectory(Path.Combine(tree,"sources"));
        Directory.CreateDirectory(Path.Combine(tree,"boot"));
        File.Copy(sourceWim,Path.Combine(tree,"sources","boot.wim"));
        byte[] header=new byte[4096];"$SDI0001"u8.CopyTo(header);
        File.WriteAllBytes(Path.Combine(tree,"boot","boot.sdi"),header);
        string iso=Path.Combine(directory,"fixture.iso");
        Create(iso,tree);
        string before=Hash(iso);
        var inspection=IsoPreparation.Inspect(iso);
        if(inspection.Status!="NotEligible"||inspection.Wim is not {ImageCount:1,BootIndex:0}||
            inspection.SdiHeaderRecognized!=true)
            throw new IOException("ISO inspection failed: "+inspection.Status+": "+inspection.Message);
        var result=await IsoPreparation.PrepareAsync(iso,directory,false);
        if(result.Status!="Blocked"||result.Directory is not null||
            result.Message.Contains("ISO attach",StringComparison.OrdinalIgnoreCase)||
            result.Message.Contains("Open ISO",StringComparison.OrdinalIgnoreCase))
            throw new IOException("ISO preparation did not reject the nonbootable WIM cleanly: "+result.Message);
        if(Hash(iso)!=before)throw new IOException("ISO bytes changed.");
        Console.WriteLine("PASS: native IMAPI2 ISO fixture, read-only attachment, WIM/SDI discovery and nonbootable image rejection.");
    }
    private static string Hash(string path)
    {
        using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void Create(string path,string tree)
    {
        object? fs=null,root=null,result=null,imageStream=null;
        IntPtr count=IntPtr.Zero;
        try
        {
            fs=Activator.CreateInstance(Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage",true)!)!;
            dynamic fsi=fs;
            fsi.FileSystemsToCreate=3; // ISO9660 + Joliet
            fsi.FreeMediaBlocks=65536;
            fsi.VolumeName="LBM_TEST";
            root=fsi.Root;
            ((dynamic)root).AddTree(tree,false);
            result=fsi.CreateResultImage();
            imageStream=((dynamic)result).ImageStream;
            var stream=(IStream)imageStream;
            count=Marshal.AllocHGlobal(sizeof(int));
            byte[] buffer=new byte[65536];
            long total=0;
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            while(true)
            {
                Marshal.WriteInt32(count,0);
                stream.Read(buffer,buffer.Length,count);
                int n=Marshal.ReadInt32(count);
                if(n<0||n>buffer.Length||total+n>128L*1024*1024)throw new IOException("Invalid fixture image stream.");
                if(n==0)break;
                output.Write(buffer,0,n);total+=n;
            }
            output.Flush(true);
        }
        finally
        {
            if(count!=IntPtr.Zero)Marshal.FreeHGlobal(count);
            foreach(var item in new[]{imageStream,result,root,fs})
                if(item is not null&&Marshal.IsComObject(item))Marshal.FinalReleaseComObject(item);
        }
    }
}
