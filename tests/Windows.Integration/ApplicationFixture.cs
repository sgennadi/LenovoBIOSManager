using System.IO.Compression;
using System.Security.Cryptography;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class ApplicationFixture
{
    internal static void Test(string fixtureFolder)
    {
        string zipPath=Path.Combine(fixtureFolder,"InertApplication.zip");
        string[] names=["GUI/LenovoBIOSManager.exe","CLI/LenovoBIOSManager.Cli.exe",
            "CLI/WinPE/LenovoBIOSManager.WinPE.exe","README.md","LICENSE"];
        using(var file=new FileStream(zipPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var zip=new ZipArchive(file,ZipArchiveMode.Create))
            foreach(var name in names)
            {
                // Deliberately non-executable text, never launched.
                using var output=new StreamWriter(zip.CreateEntry(name).Open());
                output.Write("Inert native integration fixture: "+name);
            }
        string pin;
        using(var file=File.OpenRead(zipPath))pin=Convert.ToHexString(SHA256.HashData(file));
        string drive=Path.GetPathRoot(Environment.SystemDirectory)!;
        var parent=new DirectoryInfo(Path.Combine(drive,"LBM-native-"+Guid.NewGuid().ToString("N")));
        var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(parent,acl);
        try
        {
            FirmwareReportingInfrastructure.VerifyAcl(parent,acl);
            BootPathTrust.RequireTrusted(parent.FullName);
            Assert(Rejected(()=>FirmwareReportingInfrastructure.CreateNewDirectory(parent,acl)),
                "exclusive directory creation refuses existing directory");
            Assert(Rejected(()=>ApplicationPackageStage.Stage(zipPath,"9.9.9","0.1.0",new string('0',64),parent.FullName))&&
                !parent.EnumerateFileSystemInfos().Any(),"wrong package pin produces no staged directory");
            Assert(Rejected(()=>ApplicationPackageStage.Stage(zipPath,"0.0.1","0.1.0",pin,parent.FullName))&&
                !parent.EnumerateFileSystemInfos().Any(),"downgrade staging blocked before mutation");
            var staged=ApplicationPackageStage.Stage(zipPath,"9.9.9","0.1.0",pin,parent.FullName);
            string installed=staged.Directory??throw new InvalidOperationException("Missing staged path.");
            Assert(staged.Status=="StagedForReview"&&Directory.Exists(installed)&&
                parent.EnumerateDirectories().Count()==1,"protected staging publishes only complete version");
            var verified=ApplicationPackageStage.VerifyInstalled(zipPath,"9.9.9",pin,parent.FullName);
            Assert(verified.Status=="VerifiedInstalledVersion"&&verified.Files.SequenceEqual(staged.Files),"native installed tree matches archive");
            Assert(Rejected(()=>ApplicationPackageStage.Stage(zipPath,"9.9.9","0.1.0",pin,parent.FullName)),
                "existing version never replaced");
            string exe=Path.Combine(installed,"GUI","LenovoBIOSManager.exe");
            File.WriteAllText(exe,"changed inert fixture");
            Assert(Rejected(()=>ApplicationPackageStage.VerifyInstalled(zipPath,"9.9.9",pin,parent.FullName)),
                "changed installed binary rejected");
            // The production preparation flow with injected inert transport:
            // no real HTTP, no process launch, no firmware access.
            const string cachedVersion="9.9.10";
            string assetName="LenovoBIOSManager-"+cachedVersion+"-win-x64.zip";
            string releaseBase="https://github.com/"+ApplicationUpdates.Repository+"/releases/";
            var release=new ApplicationRelease("v"+cachedVersion,cachedVersion,false,releaseBase+"tag/v"+cachedVersion,
                assetName,releaseBase+"download/v"+cachedVersion+"/"+assetName,new FileInfo(zipPath).Length,pin);
            int refreshes=0,downloads=0;
            var actions=new ApplicationPreparationActions((current,channel,token)=>{
                refreshes++;return Task.FromResult(new ApplicationUpdateReport("UpdateAvailable",current,channel,"Inert fixture",release));
            },async(_,_,_,output,progress,token)=>{
                downloads++;using var input=File.OpenRead(zipPath);
                await input.CopyToAsync(output,token);
            });
            ApplicationPreparedVersion Prepare()=>ApplicationUpdatePreparation.PrepareAsync(release,"0.1.0","stable",pin,parent.FullName,actions).GetAwaiter().GetResult();
            var first=Prepare();var second=Prepare();
            Assert(downloads==1&&refreshes==2&&first.ZipPath==second.ZipPath&&first.Installed.Directory==second.Installed.Directory,
                "guided update reuses pinned archive and prepared version after fresh release check");
            Assert(Path.GetFileName(Path.GetDirectoryName(first.ZipPath))==ApplicationUpdatePreparation.ArchiveName(cachedVersion,pin.ToLowerInvariant()),
                "cache identity is canonical and bound to version and approved digest");
            Assert(ApplicationUpdatePreparation.ArchiveName(cachedVersion,pin)!=ApplicationUpdatePreparation.ArchiveName("9.9.11",pin),
                "cache entries separated by release version");
            // Native fixture simulates deletion of its own staged version.
            Directory.Delete(first.Installed.Directory!,true);
            var recovered=Prepare();
            Assert(downloads==1&&Directory.Exists(recovered.Installed.Directory),
                "verified archive restores missing version without downloading again");
            string cachedExe=Path.Combine(recovered.Installed.Directory!,"GUI","LenovoBIOSManager.exe");
            File.WriteAllText(cachedExe,"changed inert cached version");
            Assert(Rejected(()=>Prepare())&&downloads==1&&File.ReadAllText(cachedExe)=="changed inert cached version",
                "cached archive never overwrites a conflicting installed version");
            using(var extra=new FileStream(first.ZipPath+".extra",FileMode.CreateNew))extra.WriteByte(1);
            Assert(Rejected(()=>Prepare())&&downloads==1,"unexpected archive entry rejected, no fallback download");
            File.Delete(first.ZipPath+".extra");
            byte[] original=File.ReadAllBytes(first.ZipPath);original[0]^=1;File.WriteAllBytes(first.ZipPath,original);
            Assert(Rejected(()=>Prepare())&&downloads==1&&File.ReadAllBytes(first.ZipPath).SequenceEqual(original),
                "tampered cached archive preserved and rejected");
            string spool=Path.Combine(parent.FullName,"Spool");
            string reports=Path.Combine(parent.FullName,"Reports");
            foreach(string path in new[]{spool,reports})
            {
                var dir=new DirectoryInfo(path);
                FirmwareReportingInfrastructure.CreateNewDirectory(dir,acl);
                FirmwareReportingInfrastructure.VerifyAcl(dir,acl);
                BootPathTrust.RequireTrusted(path);
            }
            // Test file delivery primitives only. No SMB, hardware or task execution.
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes("Inert delivery fixture.");
            string pending=FirmwareReportDelivery.PublishBytes(spool,bytes,true);
            string sent=FirmwareReportDelivery.PublishBytes(reports,bytes);
            Assert(File.ReadAllBytes(pending).SequenceEqual(bytes)&&File.ReadAllBytes(sent).SequenceEqual(bytes),
                "protected local pending and published bytes match");
            Assert(FirmwareReportDelivery.PublishBytes(reports,bytes)==sent&&Directory.GetFiles(reports).Length==1,
                "local delivery repeat is idempotent");
            File.WriteAllText(sent,"conflicting fixture");
            Assert(Rejected(()=>FirmwareReportDelivery.PublishBytes(reports,bytes))&&File.ReadAllText(sent)=="conflicting fixture",
                "conflicting published file preserved");
            Assert(File.Exists(pending),"pending source remains available");
        }
        finally
        {
            // Only this test's exclusively created random root is removed.
            Directory.Delete(parent.FullName,true);
        }
    }
    private static bool Rejected(Action action)
    {
        try{action();return false;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){return true;}
    }
    private static void Assert(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException("FAIL: "+label);
        Console.WriteLine("PASS: "+label);
    }
}
