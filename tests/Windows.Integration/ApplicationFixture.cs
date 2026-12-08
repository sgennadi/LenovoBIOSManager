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
