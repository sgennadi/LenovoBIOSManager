using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class SmbFixture
{
    [DllImport("Netapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint NetShareDel(string? servername,string netname,uint reserved);

    internal static void Test()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")
            throw new InvalidOperationException("Disposable CI required.");
        var now=DateTimeOffset.UtcNow;
        string id=Guid.NewGuid().ToString("N"),name="LBM_"+id;
        var parent=new DirectoryInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,"LBM-smb-"+id));
        var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(parent,acl);
        string root=Path.Combine(parent.FullName,"Reports"),spool=Path.Combine(parent.FullName,"Spool");
        string target="native-ci.example.invalid",other="other.example.invalid";
        SecurityIdentifier[] sids=[new("S-1-5-21-123-456-789-1001"),new("S-1-5-21-123-456-789-1002")];
        var scope=new ManagementScope(@"root\Microsoft\Windows\Smb");
        bool created=false,attempted=false;
        void Remove()
        {
            if(!created)return;
            var shares=FirmwareReportingInfrastructure.FindShares(scope,name);
            if(shares.Length!=1||!shares[0].Temporary||!shares[0].Path.Equals(root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to remove unexpected share.");
            uint status=NetShareDel(null,name,0);
            Assert(status==0,"native fixture share removal result "+status);
            Assert(FirmwareReportingInfrastructure.FindShares(scope,name).Length==0,"temporary SMB share removed");
            created=false;attempted=false;
        }
        try
        {
            FirmwareReportingInfrastructure.VerifyAcl(parent,acl);
            BootPathTrust.RequireTrusted(parent.FullName);
            var rootDir=new DirectoryInfo(root);
            FirmwareReportingInfrastructure.CreateNewDirectory(rootDir,acl);
            FirmwareReportingInfrastructure.CreateNewDirectory(new DirectoryInfo(spool),acl);
            foreach(var pair in new[]{(target,sids[0]),(other,sids[1])})
            {
                var dir=new DirectoryInfo(Path.Combine(root,pair.Item1));
                var childAcl=FirmwareReportingInfrastructure.ChildAcl(pair.Item2);
                FirmwareReportingInfrastructure.CreateNewDirectory(dir,childAcl);
                FirmwareReportingInfrastructure.VerifyAcl(dir,childAcl);
            }
            var rootAcl=FirmwareReportingInfrastructure.RootAcl(sids);
            rootDir.SetAccessControl(rootAcl);
            FirmwareReportingInfrastructure.VerifyAcl(rootDir,rootAcl);
            scope.Connect();
            using var smb=new ManagementClass(scope,new ManagementPath("MSFT_SmbShare"),null);
            void Create()
            {
                Assert(FirmwareReportingInfrastructure.FindShares(scope,name).Length==0,"SMB fixture name absent");
                using var parameters=FirmwareReportingInfrastructure.ShareParameters(smb,name,root,sids,true);
                attempted=true;
                FirmwareReportingInfrastructure.CreateShare(smb,parameters);
                created=true;
                FirmwareReportingInfrastructure.VerifyShare(scope,name,root,sids,true);
                Console.WriteLine("PASS: native temporary encrypted share settings and ACL readback");
            }
            string unc=@"\\localhost\"+name,destination=Path.Combine(unc,target);
            string pin=new string('A',64);
            var candidate=new FirmwareCandidate("fixture","M3AKT20A","2026-01-01",
                "https://download.lenovo.com/pccbbs/test/test.xml","https://download.lenovo.com/pccbbs/test/test.exe",null,"");
            var boot=new FirmwareBootObservation("12AB","M3AKT19A",new string('B',64),now.AddHours(-1),now);
            var queue=new FirmwareQueuePlan(1,now,"12AB","11",new(1,pin,pin,candidate),1,1,
                [new(target,"12AB0001US",1,boot)],[]);
            var job=new FirmwareWaveJob(1,now,now,pin,queue,1,@"\\files.example.invalid\Packages");
            var report=new FirmwareWaveResultReport("ReviewRequired","Synthetic SMB fixture; no firmware operation.",3,now,
                target,1,pin,pin,pin);
            byte[] bytes=FirmwareReportDelivery.Encode(report,now);
            string pending=FirmwareReportDelivery.PublishBytes(spool,bytes,true);
            using var spoolLock=new FileStream(Path.Combine(spool,"Reporting.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            bool Send()=>FirmwareReportDelivery.DeliverPending(pending,destination,target,job,pin,pin,now,
                ()=>BootPathTrust.RequireTrusted(spool,Path.GetFileName(pending)),()=>{
                    var dir=new DirectoryInfo(destination);
                    if(!dir.Exists||(dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                        throw new IOException("Fixture UNC destination unavailable.");
                });
            bool Rejected(Action action)
            {try{action();return false;}catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException){return true;}}
            Create();
            Assert(Send()&&!File.Exists(pending),"native SMB delivered pending report");
            string published=Path.Combine(destination,FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytes)));
            Assert(FirmwareReportDelivery.ReadBytes(published).SequenceEqual(bytes)&&
                File.ReadAllBytes(Path.Combine(root,target,Path.GetFileName(published))).SequenceEqual(bytes),"native SMB exact readback");
            Assert(!Directory.EnumerateFileSystemEntries(Path.Combine(root,other)).Any(),"no report routed to other folder");
            pending=FirmwareReportDelivery.PublishBytes(spool,bytes,true);
            Assert(Send()&&!File.Exists(pending)&&Directory.GetFiles(destination).Length==1,"native SMB repeat idempotent");
            pending=FirmwareReportDelivery.PublishBytes(spool,bytes,true);
            File.WriteAllText(published,"synthetic conflict");
            Assert(Rejected(()=>Send())&&File.Exists(pending)&&File.ReadAllText(published)=="synthetic conflict",
                "native SMB conflict preserves both files");
            File.Delete(published);
            Remove();
            Assert(Rejected(()=>Send())&&File.ReadAllBytes(pending).SequenceEqual(bytes),"removed share preserves pending report");
            Create();
            Assert(Send()&&!File.Exists(pending)&&FirmwareReportDelivery.ReadBytes(published).SequenceEqual(bytes),
                "native SMB recreated share resumes reporting");
            var snapshot=FirmwareDashboard.Import(unc,now);
            Assert(snapshot.History.Length==1&&snapshot.Review==1&&snapshot.Issues.Length==0,"dashboard imports native SMB report");
            Remove();
        }
        finally
        {
            if(created)Remove();
            if(!attempted&&!created)Directory.Delete(parent.FullName,true);
            else Console.Error.WriteLine("Uncertain fixture share state; preserving backing path: "+name);
        }
    }
    private static void Assert(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException("FAIL: "+label);
        Console.WriteLine("PASS: "+label);
    }
}
