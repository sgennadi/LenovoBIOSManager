using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record WinPeInjectionResult(string Status,string Message,string? Directory=null,
    string? Wim=null,uint? BootIndex=null,string? SourceSha256=null,string? WimSha256=null,
    string? ToolSha256=null,string? Log=null);

public static class WinPeInjection
{
    public static WinPeInjectionResult Prepare(string source,string sourceHash,string tool,string toolHash,string parent,string? adkRoot=null)
    {
        string? folder=null,mount=null,log=null;
        bool mountAttempted=false,storageWmiVerified=false;
        string dism=Path.Combine(Environment.SystemDirectory,"dism.exe");
        string? ocRoot=null;
        var added=new List<string>();
        try
        {
            if(!WmiProvider.IsAdministrator())return new("Blocked","Already elevated administrator or SYSTEM required.");
            if(!Environment.Is64BitProcess||
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture!=System.Runtime.InteropServices.Architecture.X64)
                return new("Blocked","Windows AMD64 technician system required.");
            if(!WimReadiness.IsSha256(sourceHash)||!WimReadiness.IsSha256(toolHash))
                return new("Blocked","Independently trusted SHA-256 pins for source WIM and WinPE CLI are required.");
            source=LocalPath(source);tool=LocalPath(tool);parent=LocalPath(parent);
            if(!Path.GetExtension(source).Equals(".wim",StringComparison.OrdinalIgnoreCase)||
                !Path.GetFileName(tool).Equals(WinPeInjectionPolicy.ToolName,StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Select a WIM and the exact WinPE CLI executable.");
            CheckInput(source);CheckInput(tool);
            using var sourceInput=File.OpenRead(source);
            using var toolInput=File.OpenRead(tool);
            if(sourceInput.Length is <=0 or >8589934592L||toolInput.Length is <=0 or >67108864L)
                return new("Blocked","Source WIM or tool exceeds supported size.");
            if(!Matches(sourceInput,sourceHash)||!Matches(toolInput,toolHash))
                return new("Blocked","Source or tool SHA-256 mismatch.");
            var before=WimReader.Inspect(source);
            string? reason=WinPeInjectionPolicy.BlockReason(before);
            if(reason is not null)return new("Blocked",reason);
            var drive=new DriveInfo(Path.GetPathRoot(parent)!);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Existing fixed local NTFS destination required.");
            BootPathTrust.RequireTrusted(parent);
            if(adkRoot is not null)
            {
                string root=LocalPath(adkRoot.Equals("auto",StringComparison.OrdinalIgnoreCase)?
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                        @"Windows Kits\10\Assessment and Deployment Kit"):adkRoot);
                string dismDir=Path.Combine(root,@"Deployment Tools\amd64\DISM");
                ocRoot=Path.Combine(root,@"Windows Preinstallation Environment\amd64\WinPE_OCs");
                BootPathTrust.RequireTrusted(dismDir,"dism.exe");
                BootPathTrust.RequireTrusted(ocRoot);
                dism=Path.Combine(dismDir,"dism.exe");
            }
            if(drive.AvailableFreeSpace<sourceInput.Length*3+4L*1024*1024*1024)
                return new("Blocked","Insufficient workspace (three WIM sizes plus 4 GiB reserve).");
            folder=Path.Combine(parent,"PE-"+Guid.NewGuid().ToString("N"));
            mount=Path.Combine(folder,"Mount");
            string scratch=Path.Combine(folder,"Scratch"),working=Path.Combine(folder,"working.wim");
            string final=Path.Combine(folder,"boot.wim");
            log=Path.Combine(folder,"Injection.log");
            if(folder.Length>180||Directory.Exists(folder)||File.Exists(folder))
                return new("Blocked","Use a shorter destination path; workspace collision or excessive path length.");
            Directory.CreateDirectory(folder);
            BootPathTrust.RequireTrusted(folder);
            Directory.CreateDirectory(mount);Directory.CreateDirectory(scratch);
            BootPathTrust.RequireTrusted(mount);BootPathTrust.RequireTrusted(scratch);
            using(var copy=new FileStream(working,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {sourceInput.CopyTo(copy);copy.Flush(true);}
            if(!Hash(working).Equals(sourceHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Staged WIM differs from the pinned source.");
            var copyInfo=WimReader.Inspect(working);
            if(!WinPeInjectionPolicy.SameImageLayout(before,copyInfo))
                throw new InvalidDataException("Copy WIM layout differs.");
            string index=before.BootIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string[] mountArgs=["/Mount-Image","/ImageFile:"+working,"/Index:"+index,"/MountDir:"+mount,"/CheckIntegrity"];
            mountAttempted=true;
            Run(dism,log,scratch,mountArgs);
            var startup=ReadStartupFiles(mount);
            string packages=Run(dism,log,scratch,["/Image:"+mount,"/Get-Packages","/Format:Table"]);
            if(ocRoot is not null)
            {
                string Dism(params string[] args)=>Run(dism,log,scratch,["/Image:"+mount,..args]);
                var intl=WinPeAdkPolicy.International(Dism("/Get-Intl"));
                var installed=WinPeAdkPolicy.Packages(packages);
                storageWmiVerified=WinPeAdkPolicy.CanIncludeStorageWmi(intl,installed,
                    cab=>File.Exists(Path.Combine(ocRoot,cab.RelativePath.Replace('/','\\'))));
                if(!storageWmiVerified)File.AppendAllText(log,"\r\nOptional StorageWMI dependency/language CABs unavailable; Win32 USB discovery fallback.\r\n");
                var missing=WinPeAdkPolicy.Missing(intl,installed,storageWmiVerified);
                var neutral=installed.Where(p=>p.Language=="").ToDictionary(p=>p.Component,p=>p.Version);
                // All required source files must exist before the first add.
                foreach(var cab in missing)
                {
                    string file=Path.Combine(ocRoot,cab.RelativePath.Replace('/','\\'));
                    BootPathTrust.RequireTrusted(Path.GetDirectoryName(file)!,Path.GetFileName(file));
                    CheckInput(file);
                }
                foreach(var cab in missing)
                {
                    string file=Path.Combine(ocRoot,cab.RelativePath.Replace('/','\\'));
                    using var cabLock=File.OpenRead(file);
                    var version=WinPeAdkPolicy.ValidateCab(Dism("/Get-PackageInfo","/PackagePath:"+file),
                        cab,intl.ImageVersion,neutral.GetValueOrDefault(cab.Component));
                    Dism("/Add-Package","/PackagePath:"+file);
                    if(cab.Language=="")neutral[cab.Component]=version;
                    added.Add(cab.RelativePath);
                    var state=WinPeAdkPolicy.Packages(Dism("/Get-Packages","/Format:Table"));
                    if(!state.Any(p=>p.Component==cab.Component&&p.Language==cab.Language&&p.Version==version))
                        throw new InvalidDataException("DISM did not report the expected installed package.");
                }
                packages=Dism("/Get-Packages","/Format:Table");
                if(WinPeAdkPolicy.Missing(intl,WinPeAdkPolicy.Packages(packages),storageWmiVerified).Length!=0)
                    throw new InvalidDataException("Component or language verification incomplete.");
            }
            if(!WinPeInjectionPolicy.HasRequiredPackages(packages))
                throw new InvalidDataException("Installed neutral AMD64 WinPE-WMI and WinPE-NetFX components are required. Use the ADK injection mode if missing.");
            string app=Path.Combine(mount,WinPeInjectionPolicy.ImageDirectory);
            if(Directory.Exists(app)||File.Exists(app))
                throw new IOException("Application directory already exists; no overwrite.");
            Directory.CreateDirectory(app);
            string destination=Path.Combine(app,WinPeInjectionPolicy.ToolName);
            using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {toolInput.CopyTo(output);output.Flush(true);}
            if(!Hash(destination).Equals(toolHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Injected tool hash mismatch.");
            VerifyStartupFiles(mount,startup);
            Run(dism,log,scratch,["/Unmount-Image","/MountDir:"+mount,"/Commit","/CheckIntegrity"]);
            mountAttempted=false;
            var after=WimReader.Inspect(working);
            if(!WinPeInjectionPolicy.SameImageLayout(before,after))
                throw new InvalidDataException("Committed image metadata changed unexpectedly.");
            // Reopen the committed image read-only and verify the embedded bytes.
            if(Directory.EnumerateFileSystemEntries(mount).Any())
                throw new IOException("Mount directory not empty after commit.");
            mountAttempted=true;
            Run(dism,log,scratch,[..mountArgs,"/ReadOnly"]);
            VerifyStartupFiles(mount,startup);
            if(!Hash(destination).Equals(toolHash,StringComparison.OrdinalIgnoreCase)||
                !WinPeInjectionPolicy.HasRequiredPackages(Run(dism,log,scratch,["/Image:"+mount,"/Get-Packages","/Format:Table"])))
                throw new InvalidDataException("Committed payload or component verification failed.");
            if(ocRoot is not null)
            {
                var intl=WinPeAdkPolicy.International(Run(dism,log,scratch,["/Image:"+mount,"/Get-Intl"]));
                var installed=WinPeAdkPolicy.Packages(Run(dism,log,scratch,["/Image:"+mount,"/Get-Packages","/Format:Table"]));
                if(WinPeAdkPolicy.Missing(intl,installed,storageWmiVerified).Length!=0)
                    throw new InvalidDataException("Committed image component language verification failed.");
            }
            Run(dism,log,scratch,["/Unmount-Image","/MountDir:"+mount,"/Discard"]);
            mountAttempted=false;
            if(!Matches(sourceInput,sourceHash)||!Matches(toolInput,toolHash))
                throw new IOException("Source changed while preparing the image.");
            string resultHash=Hash(working);
            File.Move(working,final,false);
            using(var manifest=new FileStream(Path.Combine(folder,"Injection.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(manifest,new{Schema=1,Status="InjectedForReview",CreatedUtc=DateTimeOffset.UtcNow,
                    BootIndex=before.BootIndex,SourceSha256=sourceHash.ToUpperInvariant(),WimSha256=resultHash,
                    ToolSha256=toolHash.ToUpperInvariant(),AdkComponentsAdded=added.ToArray(),StorageWmiChainVerified=storageWmiVerified,
                    StartupFilesUnchanged=true,StartupFiles=startup,
                    ImagePath=WinPeInjectionPolicy.ImageDirectory+"/"+WinPeInjectionPolicy.ToolName,
                    AuditCommand=@"X:\LenovoBIOSManager\LenovoBIOSManager.WinPE.exe audit --log-directory X:\LenovoBIOSManager\Logs --silent",
                    Note="Image edited offline. No startup script changed; no password included or firmware operation attempted. The audit command requires the current bundled WinPE CLI; X: logs are volatile."},Codec.Json);
                manifest.Flush(true);
            }
            return new("InjectedForReview","Tool injected and verified in a separate WIM. Source unchanged; actual WinPE runtime and boot not verified.",
                folder,final,before.BootIndex,sourceHash,resultHash,toolHash,log);
        }
        catch(Exception ex)
        {
            string cleanup="";
            if(mountAttempted&&mount is not null&&folder is not null&&log is not null)
            {
                try
                {
                    // Only our unique mount path. Never global DISM cleanup or
                    // recursive deletion of an uncertain mounted directory.
                    Run(dism,log,Path.Combine(folder,"Scratch"),["/Unmount-Image","/MountDir:"+mount,"/Discard"]);
                    cleanup=" Private mount discard acknowledged.";
                }
                catch(Exception){cleanup=" Private mount state uncertain; inspect DISM log and mount directory before manual cleanup.";}
            }
            return new(folder is null?"Blocked":"Incomplete",
                $"{ex.GetType().Name}: {ex.Message}.{cleanup} Partial workspace retained; do not deploy.",folder,Log:log);
        }
    }

    private static string LocalPath(string value)
    {
        string path=Path.GetFullPath(value);
        if(path.Length>240||path.Length<4||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            path[3..].Contains(':')||path.Any(char.IsControl))
            throw new ArgumentException("Canonical local drive path required.");
        return path;
    }
    private static void CheckInput(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists||(file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new IOException("Missing or redirected source file.");
        for(var dir=file.Directory;dir is not null;dir=dir.Parent)
            if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Source path contains redirected directory.");
    }
    private static string Hash(string path)
    {using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private static bool Matches(FileStream stream,string expected)
    {
        stream.Position=0;
        string actual=Convert.ToHexString(SHA256.HashData(stream));
        stream.Position=0;
        return actual.Equals(expected,StringComparison.OrdinalIgnoreCase);
    }

    internal sealed record StartupFile(string RelativePath,string? Sha256);
    // No new automatic provisioning or boot-shell replacement is authorized.
    // Verify the existing startup scripts before commit and after a native
    // read-only remount. Missing files must remain missing.
    internal static StartupFile[] ReadStartupFiles(string mount)=>
        new[]{@"Windows\System32\startnet.cmd",@"Windows\System32\winpeshl.ini"}
        .Select(relative=>{
            string path=mount;
            var parts=relative.Split('\\');
            for(int n=0;n<parts.Length;n++)
            {
                path=Path.Combine(path,parts[n]);
                var metadata=MountedEntry(path);
                if(metadata is null)return new StartupFile(relative,null);
                var entry=metadata.Value;
                bool folder=n<parts.Length-1;
                if(!AllowedMountedEntry((FileAttributes)entry.Attributes,entry.ReparseTag,folder))
                    throw new InvalidDataException($"Invalid mounted startup entry: {relative}; component={parts[n]}; attributes=0x{entry.Attributes:X8}; tag=0x{entry.ReparseTag:X8}");
                if(!folder&&(((ulong)entry.SizeHigh<<32)|entry.SizeLow)>1024*1024)
                    throw new InvalidDataException("Startup file exceeds size limit: "+relative);
            }
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length>1024*1024)throw new InvalidDataException("Startup file exceeds size limit: "+relative);
            return new StartupFile(relative,Convert.ToHexString(SHA256.HashData(input)));
        }).ToArray();

    // DISM exposes WIM-backed entries using IO_REPARSE_TAG_WIM. This
    // exception is local to our private mounted image and is not used
    // for external files, source paths, junctions or symbolic links.
    internal static bool AllowedMountedEntry(FileAttributes attributes,uint tag,bool folder)
    {
        const uint WimMountTag=0x80000008;
        bool reparse=(attributes&FileAttributes.ReparsePoint)!=0;
        return ((attributes&FileAttributes.Directory)!=0)==folder&&
            (attributes&FileAttributes.Encrypted)==0&&
            (reparse?tag==WimMountTag:tag==0)&&
            ((attributes&FileAttributes.Offline)==0||reparse&&tag==WimMountTag);
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint SizeHigh,SizeLow,ReparseTag,Reserved;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)]public string AlternateName;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="FindFirstFileW",ExactSpelling=true,SetLastError=true)]
    private static extern IntPtr FindFirstFile(string path,out FindData data);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    private static FindData? MountedEntry(string path)
    {
        var handle=FindFirstFile(path,out var data);
        if(handle==new IntPtr(-1))
        {
            int error=Marshal.GetLastPInvokeError();
            if(error is 2 or 3)return null;
            throw new Win32Exception(error);
        }
        try
        {
            if((data.Attributes&(uint)FileAttributes.ReparsePoint)==0)data.ReparseTag=0;
            return data;
        }
        finally{FindClose(handle);}
    }

    internal static void VerifyStartupFiles(string mount,StartupFile[] expected)
    {
        if(!ReadStartupFiles(mount).SequenceEqual(expected))
            throw new InvalidDataException("WinPE startup files changed; no automatic startup changes authorized.");
    }

    internal static string Run(string dism,string log,string scratch,string[] arguments)
    {
        var start=new ProcessStartInfo(dism){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(dism)!};
        start.ArgumentList.Add("/English");
        start.ArgumentList.Add("/LogPath:"+Path.Combine(Path.GetDirectoryName(log)!,"DISM.log"));
        start.ArgumentList.Add("/ScratchDir:"+scratch);
        foreach(string a in arguments)start.ArgumentList.Add(a);
        File.AppendAllText(log,"\r\n"+DateTimeOffset.UtcNow.ToString("O")+" DISM "+string.Join(" | ",arguments)+"\r\n");
        using var process=Process.Start(start)??throw new IOException("DISM did not start.");
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        process.WaitForExit(); // Never kill a servicing process during a mount/commit.
        string result=stdout.GetAwaiter().GetResult();
        File.AppendAllText(log,result+"\r\n"+stderr.GetAwaiter().GetResult()+"\r\nExit: "+process.ExitCode+"\r\n");
        if(process.ExitCode!=0)throw new IOException("DISM returned "+process.ExitCode+". See logs.");
        return result;
    }
}
