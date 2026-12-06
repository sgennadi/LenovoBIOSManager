using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record WinPeIsoResult(string Status,string Message,string? Directory=null,string? Iso=null,
    string? Sha256=null,string? WimSha256=null,string? Log=null);

public static class WinPeIsoBuilder
{
    private sealed record InjectionManifest(int Schema,string Status,string WimSha256,string ToolSha256,uint BootIndex);
    private sealed record MediaFile(string Path,long Bytes,string Sha256);

    public static WinPeIsoResult Build(string injectionFolder,string wimHash,string parent,string adkRoot,bool bootEx=false)
    {
        string? workspace=null,log=null;
        try
        {
            if(!WmiProvider.IsAdministrator())return new("Blocked","Already elevated administrator or SYSTEM required.");
            if(!Environment.Is64BitProcess||System.Runtime.InteropServices.RuntimeInformation.OSArchitecture!=
                System.Runtime.InteropServices.Architecture.X64)
                return new("Blocked","AMD64 Windows technician system required.");
            if(!WimReadiness.IsSha256(wimHash))return new("Blocked","Approved injected WIM SHA-256 required.");
            injectionFolder=Local(injectionFolder);parent=Local(parent);
            adkRoot=Local(adkRoot.Equals("auto",StringComparison.OrdinalIgnoreCase)?
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Windows Kits\10\Assessment and Deployment Kit"):adkRoot);
            BootPathTrust.RequireTrusted(injectionFolder,"Injection.json","boot.wim");
            BootPathTrust.RequireTrusted(parent);
            var drive=new DriveInfo(Path.GetPathRoot(parent)!);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Trusted local NTFS output required.");
            using var manifestInput=File.OpenRead(Path.Combine(injectionFolder,"Injection.json"));
            if(manifestInput.Length is <=0 or >1048576)return new("Blocked","Invalid injection manifest size.");
            var manifest=JsonSerializer.Deserialize<InjectionManifest>(manifestInput,Codec.Json);
            if(manifest is null||manifest.Schema!=1||manifest.Status!="InjectedForReview"||
                !WimReadiness.IsSha256(manifest.ToolSha256)||
                !string.Equals(manifest.WimSha256,wimHash,StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Injection manifest differs from approved WIM.");
            string wim=Path.Combine(injectionFolder,"boot.wim");
            using var wimInput=File.OpenRead(wim);
            if(wimInput.Length is <=0 or >WinPeIsoPolicy.MaxMediaBytes||!Hash(wimInput).Equals(wimHash,StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Injected WIM too large or hash mismatch.");
            var wimInfo=WimReader.Inspect(wim);
            if(!wimInfo.Eligible||wimInfo.BootIndex!=manifest.BootIndex)
                return new("Blocked","Injected WIM boot index or architecture mismatch.");
            string template=Path.Combine(adkRoot,@"Windows Preinstallation Environment\amd64\Media");
            string tools=Path.Combine(adkRoot,@"Deployment Tools\amd64\Oscdimg");
            BootPathTrust.RequireTrusted(template);
            BootPathTrust.RequireTrusted(tools,"oscdimg.exe","etfsboot.com","efisys.bin");
            string peRoot=Path.Combine(adkRoot,"Windows Preinstallation Environment");
            string deploymentRoot=Path.Combine(adkRoot,"Deployment Tools");
            string environment=Path.Combine(deploymentRoot,"DandISetEnv.bat");
            string copyPe=Path.Combine(peRoot,"copype.cmd");
            string makeMedia=Path.Combine(peRoot,"MakeWinPEMedia.cmd");
            if(bootEx)
            {
                BootPathTrust.RequireTrusted(deploymentRoot,"DandISetEnv.bat");
                BootPathTrust.RequireTrusted(peRoot,"copype.cmd","MakeWinPEMedia.cmd");
                if(!new[]{environment,copyPe,makeMedia,parent}.All(WinPeIsoPolicy.ValidBatchPath))
                    return new("Blocked","Simple local paths without shell expansion characters required.");
                if(new FileInfo(makeMedia).Length is <=0 or >1048576||
                    !File.ReadAllText(makeMedia).Contains("/bootex",StringComparison.OrdinalIgnoreCase))
                    return new("Blocked","MakeWinPEMedia lacks /bootex. ADK 10.1.26100.2454 or later required.");
            }
            var inventory=Inventory(template,skipWim:true);
            if(inventory.Any(f=>f.Path.Equals("sources/install.wim",StringComparison.OrdinalIgnoreCase)||
                f.Path.Equals("sources/install.esd",StringComparison.OrdinalIgnoreCase)))
                return new("Blocked","ADK WinPE media template required, not Windows installation media.");
            var required=WinPeIsoPolicy.RequiredFiles.Where(p=>p!="sources/boot.wim");
            if(required.Any(p=>!inventory.Any(f=>f.Path.Equals(p,StringComparison.OrdinalIgnoreCase))))
                return new("Blocked","ADK boot files missing.");
            long total=checked(inventory.Sum(f=>f.Bytes)+wimInput.Length);
            if(total>WinPeIsoPolicy.MaxMediaBytes||drive.AvailableFreeSpace<total*3+(bootEx?4L*1024*1024*1024:512L*1024*1024))
                return new("Blocked","Media exceeds 4 GiB pilot limit or insufficient free space.");
            workspace=Path.Combine(parent,"ISO-"+Guid.NewGuid().ToString("N"));
            if(workspace.Length>170||Directory.Exists(workspace)||File.Exists(workspace))
                return new("Blocked","Workspace path too long or collision.");
            Directory.CreateDirectory(workspace);
            BootPathTrust.RequireTrusted(workspace);
            string mediaRoot=bootEx?Path.Combine(workspace,"WinPE"):workspace;
            string media=Path.Combine(mediaRoot,"Media");
            if(bootEx)
            {
                if(!WinPeIsoPolicy.ValidBatchPath(mediaRoot)||Directory.Exists(mediaRoot))
                    throw new InvalidDataException("Invalid CopyPE workspace.");
                log=Path.Combine(workspace,"CopyPE.log");
                RunAdkBatch(workspace,log,"CopyPE",environment,$"call \"{copyPe}\" amd64 \"{mediaRoot}\"");
                BootPathTrust.RequireTrusted(media);
                if(!SameInventory(Inventory(media,true),inventory))
                    throw new InvalidDataException("CopyPE media differs from approved ADK template.");
                string baseWim=Path.Combine(media,@"sources\boot.wim");
                BootPathTrust.RequireTrusted(Path.GetDirectoryName(baseWim)!,Path.GetFileName(baseWim));
                // This is only the freshly generated private CopyPE copy.
                File.Delete(baseWim);
            }
            else
            {
                Directory.CreateDirectory(media);
                foreach(var file in inventory)
                {
                    string source=Path.Combine(template,file.Path.Replace('/','\\'));
                    string target=Path.Combine(media,file.Path.Replace('/','\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var input=File.OpenRead(source);
                    Copy(input,target);
                    if(!HashFile(target).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("ADK template changed while copying.");
                }
            }
            string targetWim=Path.Combine(media,@"sources\boot.wim");
            Directory.CreateDirectory(Path.GetDirectoryName(targetWim)!);
            Copy(wimInput,targetWim);
            if(!HashFile(targetWim).Equals(wimHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Staged boot.wim differs.");
            if(!bootEx)foreach(string name in new[]{"etfsboot.com","efisys.bin"})
            {
                using var input=File.OpenRead(Path.Combine(tools,name));
                if(input.Length is <=0 or >32L*1024*1024)throw new InvalidDataException("Invalid ADK boot image size.");
                Copy(input,Path.Combine(workspace,name));
            }
            var staged=Inventory(media,false);
            var expected=inventory.Append(new MediaFile("sources/boot.wim",wimInput.Length,wimHash.ToUpperInvariant()))
                .OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();
            if(!SameInventory(staged,expected))throw new InvalidDataException("Staged media inventory differs.");
            string iso=Path.Combine(workspace,"LenovoBIOSManager-WinPE.iso");
            log=Path.Combine(workspace,bootEx?"MakeWinPEMedia.log":"Oscdimg.log");
            if(bootEx)
            {
                if(File.Exists(iso)||Directory.Exists(iso))throw new IOException("ISO output already exists.");
                RunAdkBatch(workspace,log,"MakeMedia",environment,WinPeIsoPolicy.BootExCommand(makeMedia,mediaRoot,iso));
            }
            else
            {
            var start=new ProcessStartInfo(Path.Combine(tools,"oscdimg.exe")){UseShellExecute=false,
                CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=workspace};
            foreach(string arg in WinPeIsoPolicy.Arguments())start.ArgumentList.Add(arg);
            using(var process=Process.Start(start)??throw new IOException("Oscdimg did not start."))
            {
                var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                File.WriteAllText(log,output.GetAwaiter().GetResult()+"\r\n"+error.GetAwaiter().GetResult()+"\r\nExit: "+process.ExitCode);
                if(process.ExitCode!=0)throw new IOException("Oscdimg returned "+process.ExitCode+". See log.");
            }
            }
            using var isoInput=File.OpenRead(iso);
            if(!WinPeIsoPolicy.HasDualBootCatalog(isoInput))throw new InvalidDataException("BIOS/UEFI El Torito catalog verification failed.");
            MediaFile[] verifiedFiles;
            using(var attached=IsoMount.Open(iso))
            {
                attached.VerifyMapping();
                // Windows exposes UDF read-only. Compare every expected file,
                // not just the WIM, and reject unexpected visible media files.
                var actual=Inventory(attached.Root,false,requireAcl:false);
                if(bootEx)
                {
                    if(!SameInventory(actual.Where(f=>!WinPeIsoPolicy.IsBootExLoader(f.Path)).ToArray(),
                        expected.Where(f=>!WinPeIsoPolicy.IsBootExLoader(f.Path)).ToArray())||
                        WinPeIsoPolicy.RequiredFiles.Any(p=>!actual.Any(f=>f.Path.Equals(p,StringComparison.OrdinalIgnoreCase)&&f.Bytes>0)))
                        throw new InvalidDataException("BootEx ISO has unexpected non-loader changes or missing files.");
                    var loader=actual.Single(f=>f.Path.Equals("efi/boot/bootx64.efi",StringComparison.OrdinalIgnoreCase));
                    var original=expected.Single(f=>f.Path.Equals("efi/boot/bootx64.efi",StringComparison.OrdinalIgnoreCase));
                    // A stock loader may already be CA 2023. Do not infer
                    // signing chain or hardware trust from a hash difference.
                    File.AppendAllText(log,"\r\nUEFI loader hash changed: "+(loader.Sha256!=original.Sha256)+"\r\n");
                }
                else if(!SameInventory(actual,expected))throw new InvalidDataException("ISO file inventory differs from staged media.");
                verifiedFiles=actual;
                var verified=WimReader.Inspect(Path.Combine(attached.Root,@"sources\boot.wim"));
                if(!WinPeInjectionPolicy.SameImageLayout(wimInfo,verified))
                    throw new InvalidDataException("ISO boot.wim metadata differs.");
                attached.VerifyMapping();
            }
            if(!Hash(wimInput).Equals(wimHash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Original injected WIM changed.");
            string isoHash=Hash(isoInput);
            using(var report=new FileStream(Path.Combine(workspace,"ISO.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(report,new{Schema=1,Status="BuiltForReview",CreatedUtc=DateTimeOffset.UtcNow,
                    IsoSha256=isoHash,WimSha256=wimHash,manifest.BootIndex,Files=verifiedFiles,
                    BootProfile=bootEx?"Microsoft MakeWinPEMedia /bootex requested":"Stock ADK",
                    BootCatalog="BIOS and UEFI structural validation",
                    Note="No boot attempted. Secure Boot CA and hardware compatibility require independent verification."},Codec.Json);
                report.Flush(true);
            }
            return new("BuiltForReview","ISO created and readback verified. No boot or firmware change attempted.",workspace,iso,isoHash,wimHash,log);
        }
        catch(Exception ex){return new(workspace is null?"Blocked":"Incomplete",
            $"{ex.GetType().Name}: {ex.Message}. Partial workspace retained; do not deploy.",workspace,Log:log);}
    }
    private static void RunAdkBatch(string workspace,string log,string stage,string environment,string command)
    {
        string fileName=stage+".cmd";
        using(var output=new FileStream(Path.Combine(workspace,fileName),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(output,System.Text.Encoding.ASCII))
            writer.Write("@echo off\r\nsetlocal DisableDelayedExpansion\r\ncall \""+environment+
                "\"\r\nif errorlevel 1 exit /b 1\r\n"+command+"\r\nexit /b %errorlevel%\r\n");
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=workspace,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
        start.ArgumentList.Add("/d");start.ArgumentList.Add("/v:off");start.ArgumentList.Add("/c");start.ArgumentList.Add(fileName);
        start.Environment["PATH"]=Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["COMSPEC"]=Path.Combine(Environment.SystemDirectory,"cmd.exe");
        using var process=Process.Start(start)??throw new IOException("ADK batch tool did not start.");
        process.StandardInput.Close();
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        File.WriteAllText(log,stdout.GetAwaiter().GetResult()+"\r\n"+stderr.GetAwaiter().GetResult()+"\r\nExit: "+process.ExitCode);
        if(process.ExitCode!=0)throw new IOException(stage+" failed. No fallback; see log.");
    }

    private static MediaFile[] Inventory(string root,bool skipWim,bool requireAcl=true)
    {
        var result=new List<MediaFile>();int directories=0;long total=0;
        void Walk(string folder,int depth)
        {
            if(depth>12||++directories>1024||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Unexpected media directory tree.");
            var items=new DirectoryInfo(folder).EnumerateFileSystemInfos().Take(8193).ToArray();
            if(items.Length>8192)throw new InvalidDataException("Media directory too large.");
            if(requireAcl)BootPathTrust.RequireTrusted(folder,items.OfType<FileInfo>().Select(f=>f.Name).ToArray());
            foreach(var item in items)
            {
                if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Reparse point in media.");
                string path=Path.GetRelativePath(root,item.FullName).Replace('\\','/');
                if(!WinPeIsoPolicy.ValidMediaPath(path))throw new InvalidDataException("Unsupported media path.");
                if(item is DirectoryInfo sub){Walk(sub.FullName,depth+1);continue;}
                if(skipWim&&path.Equals("sources/boot.wim",StringComparison.OrdinalIgnoreCase))continue;
                if(item is not FileInfo file||result.Count>=8192)throw new InvalidDataException("Unexpected media file.");
                using var input=File.OpenRead(file.FullName);
                total=checked(total+input.Length);
                if(total>WinPeIsoPolicy.MaxMediaBytes)throw new InvalidDataException("Media size limit exceeded.");
                result.Add(new(path,input.Length,Hash(input)));
            }
        }
        Walk(root,0);
        if(result.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Count)
            throw new InvalidDataException("Duplicate media paths.");
        return result.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static bool SameInventory(MediaFile[] a,MediaFile[] b)=>
        a.Length==b.Length&&a.Zip(b).All(x=>x.First.Path.Equals(x.Second.Path,StringComparison.OrdinalIgnoreCase)&&
            x.First.Bytes==x.Second.Bytes&&x.First.Sha256.Equals(x.Second.Sha256,StringComparison.OrdinalIgnoreCase));
    private static string Local(string value)
    {
        string path=Path.GetFullPath(value);
        if(path.Length is <4 or >220||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            path[3..].Contains(':')||path.Any(char.IsControl))throw new ArgumentException("Local drive path required.");
        return path;
    }
    private static void Copy(FileStream input,string destination)
    {
        input.Position=0;
        using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        input.CopyTo(output);output.Flush(true);
    }
    private static string HashFile(string path){using var input=File.OpenRead(path);return Hash(input);}
    private static string Hash(Stream input)
    {input.Position=0;string hash=Convert.ToHexString(SHA256.HashData(input));input.Position=0;return hash;}
}
