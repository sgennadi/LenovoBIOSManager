using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LenovoBiosManager.Windows;
using LenovoBiosManager.Core;

internal static class WimServicingFixture
{
    private static string Hash(string path)
    {using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private static void Assert(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException("FAIL: "+message);
        Console.WriteLine("PASS: "+message);
    }
    private static bool Rejected(Action action)
    {
        try{action();return false;}
        catch(InvalidDataException){return true;}
    }
    internal static void Test(string source,string fixtureFolder)
    {
        Assert(WinPeInjection.AllowedMountedEntry(FileAttributes.ReparsePoint|FileAttributes.Offline,0x80000008,false),
            "native WIM projection tag accepted only in mounted-image verification");
        Assert(!WinPeInjection.AllowedMountedEntry(FileAttributes.ReparsePoint,0xA000000C,false)&&
            !WinPeInjection.AllowedMountedEntry(FileAttributes.ReparsePoint|FileAttributes.Directory,0xA0000003,true)&&
            !WinPeInjection.AllowedMountedEntry(FileAttributes.Offline,0,false),
            "symlinks, junctions and unrelated offline files rejected");
        string sourceHash=Hash(source);
        string dir=Path.Combine(fixtureFolder,"WimServicing");
        Directory.CreateDirectory(dir);
        string working=Path.Combine(dir,"working.wim"),mount=Path.Combine(dir,"Mount"),
            scratch=Path.Combine(dir,"Scratch"),log=Path.Combine(dir,"Servicing.log");
        Directory.CreateDirectory(mount);Directory.CreateDirectory(scratch);
        File.Copy(source,working,false);
        Assert(Hash(working)==sourceHash,"native servicing begins with byte-identical private WIM copy");
        string dism=Path.Combine(Environment.SystemDirectory,"dism.exe");
        string[] mountArgs=["/Mount-Image","/ImageFile:"+working,"/Index:1","/MountDir:"+mount,"/CheckIntegrity"];
        bool mountAttempted=false;
        try
        {
            mountAttempted=true;
            WinPeInjection.Run(dism,log,scratch,mountArgs);
            string original=Path.Combine(mount,"fixture.txt");
            Assert(File.Exists(original),"native DISM mount exposes original captured payload");
            string originalHash=Hash(original);
            var empty=WinPeInjection.ReadStartupFiles(mount);
            Assert(empty.All(f=>f.Sha256 is null),"native fixture has no WinPE startup files");
            string system32=Path.Combine(mount,"Windows","System32");
            Directory.CreateDirectory(system32);
            string startnet=Path.Combine(system32,"startnet.cmd");
            // Inert contents, never executed; fixture is not a bootable image.
            File.WriteAllText(startnet,"@rem inert startup fixture\r\n",Encoding.ASCII);
            var expected=WinPeInjection.ReadStartupFiles(mount);
            Assert(Rejected(()=>WinPeInjection.VerifyStartupFiles(mount,empty)),"unexpected new startup script rejected");
            File.WriteAllText(startnet,"@rem changed fixture\r\n",Encoding.ASCII);
            Assert(Rejected(()=>WinPeInjection.VerifyStartupFiles(mount,expected)),"modified startup script rejected");
            File.WriteAllText(startnet,"@rem inert startup fixture\r\n",Encoding.ASCII);
            WinPeInjection.VerifyStartupFiles(mount,expected);
            string payload=Path.Combine(mount,"reviewed-payload.txt");
            File.WriteAllText(payload,"Offline WIM integration only",Encoding.UTF8);
            string payloadHash=Hash(payload);
            WinPeInjection.Run(dism,log,scratch,["/Unmount-Image","/MountDir:"+mount,"/Commit","/CheckIntegrity"]);
            mountAttempted=false;
            Assert(Hash(working)!=sourceHash&&Hash(source)==sourceHash,"native commit modifies only private WIM copy");
            var info=WimReader.Inspect(working);
            Assert(info.ImageCount==1&&info.BootIndex==0&&!info.Eligible,
                "servicing data WIM does not make it bootable");
            Assert(!Directory.EnumerateFileSystemEntries(mount).Any(),"mount directory empty after commit");
            mountAttempted=true;
            WinPeInjection.Run(dism,log,scratch,[..mountArgs,"/ReadOnly"]);
            Assert(Hash(original)==originalHash&&Hash(payload)==payloadHash,"native read-only remount verifies original and injected bytes");
            WinPeInjection.VerifyStartupFiles(mount,expected);
            WinPeInjection.Run(dism,log,scratch,["/Unmount-Image","/MountDir:"+mount,"/Discard"]);
            mountAttempted=false;
            Assert(Hash(source)==sourceHash,"source WIM SHA-256 unchanged after native servicing");
        }
        finally
        {
            if(mountAttempted)
            {
                try{WinPeInjection.Run(dism,log,scratch,["/Unmount-Image","/MountDir:"+mount,"/Discard"]);mountAttempted=false;}
                catch(Exception)
                {
                    // The outer PowerShell runner must not recursively remove
                    // a directory with an uncertain mount.
                    File.WriteAllText(Path.Combine(fixtureFolder,"MountStateUncertain.txt"),mount);
                }
            }
        }
        // Use a real ADK PE image, if the technician system already contains
        // matching tools. Never download installers or mount the host OS.
        TestInstalledAdk(source,sourceHash);
    }

    private static void TestInstalledAdk(string dataWim,string dataHash)
    {
        string adk=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            @"Windows Kits\10\Assessment and Deployment Kit");
        string tool=Path.GetFullPath(Path.Combine("out","CLI","WinPE",WinPeInjectionPolicy.ToolName));
        string source=Path.Combine(adk,@"Windows Preinstallation Environment\amd64\en-us\winpe.wim");
        if(!File.Exists(tool)||!File.Exists(source)||!File.Exists(Path.Combine(adk,@"Deployment Tools\amd64\DISM\dism.exe"))||
            !Directory.Exists(Path.Combine(adk,@"Windows Preinstallation Environment\amd64\WinPE_OCs")))
        {
            Console.WriteLine("NOT TESTED: actual ADK WinPE injection (installed matching ADK/add-on or built CLI not available).");
            return;
        }
        var parent=new DirectoryInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,
            "LBM-WinPE-fixture-"+Guid.NewGuid().ToString("N")));
        var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(parent,acl);
        bool uncertain=false;
        try
        {
            FirmwareReportingInfrastructure.VerifyAcl(parent,acl);
            BootPathTrust.RequireTrusted(parent.FullName);
            string toolHash=Hash(tool),sourceHash=Hash(source);
            var rejected=WinPeInjection.Prepare(dataWim,dataHash,tool,toolHash,parent.FullName,adk);
            Assert(rejected.Status=="Blocked"&&rejected.Directory is null&&!parent.EnumerateFileSystemInfos().Any(),
                "production injection rejects native nonbootable WIM before creating a workspace");
            var wrong=WinPeInjection.Prepare(source,new string('0',64),tool,toolHash,parent.FullName,adk);
            Assert(wrong.Status=="Blocked"&&wrong.Directory is null&&!parent.EnumerateFileSystemInfos().Any(),
                "production injection rejects wrong source pin without output");
            var result=WinPeInjection.Prepare(source,sourceHash,tool,toolHash,parent.FullName,adk);
            uncertain=result.Message.Contains("mount state uncertain",StringComparison.OrdinalIgnoreCase);
            if(result.Status!="InjectedForReview"&&result.Log is string path&&File.Exists(path))
                Console.WriteLine(File.ReadAllText(path));
            Assert(result.Status=="InjectedForReview"&&result.Wim is not null&&result.Directory is not null,
                "real installed ADK WinPE injection: "+result.Status+" "+result.Message);
            var after=WimReader.Inspect(result.Wim!);
            Assert(WinPeInjectionPolicy.SameImageLayout(WimReader.Inspect(source),after)&&
                Hash(result.Wim!)==result.WimSha256&&Hash(source)==sourceHash&&Hash(tool)==toolHash,
                "real WinPE output keeps boot index and source/tool pins");
            using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(result.Directory!,"Injection.json")));
            Assert(manifest.RootElement.GetProperty("StartupFilesUnchanged").GetBoolean(),
                "real WinPE injection preserves startup files after commit/remount");
            Console.WriteLine("PASS: actual ADK WinPE WIM serviced and verified; boot not attempted.");
        }
        finally
        {
            if(!uncertain)parent.Delete(true);
            else Console.WriteLine("WARNING: retained private ADK fixture because mount state is uncertain: "+parent.FullName);
        }
    }
}
