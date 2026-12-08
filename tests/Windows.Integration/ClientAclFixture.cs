using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class ClientAclFixture
{
    // Disposable, standalone Windows runner only. No domain accounts,
    // group changes, logon-right changes, credentials in logs or network logons
    // to external servers. Use two real local unprivileged tokens for NTFS I/O.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct UserInfo1
    {
        public string Name,Password;
        public uint PasswordAge,Privilege;
        public string? HomeDirectory,Comment;
        public uint Flags;
        public string? ScriptPath;
    }
    [DllImport("Netapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint NetUserAdd(string? server,uint level,ref UserInfo1 info,out uint parameterError);
    [DllImport("Netapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint NetUserDel(string? server,string name);
    [DllImport("advapi32.dll",EntryPoint="LogonUserW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(string name,string domain,string password,int logonType,int provider,
        out SafeAccessTokenHandle token);

    [DllImport("kernel32.dll",EntryPoint="RemoveDirectoryW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectory(string path);
    [DllImport("kernel32.dll",EntryPoint="DeleteFileW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFile(string path);

    private static void RequireDeleteDenied(string path,bool directory,string label)
    {
        // Directory.Delete can map ERROR_ACCESS_DENIED to a generic IOException
        // with a managed HRESULT. Observe the native result instead; do not
        // count a missing path, sharing violation or arbitrary I/O error as denial.
        bool removed=directory?RemoveDirectory(path):DeleteFile(path);
        int error=Marshal.GetLastWin32Error();
        Assert(!removed&&error==5,label+" (Win32 error "+error+")");
    }

    internal static void Test()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||!WmiProvider.IsAdministrator())
            throw new InvalidOperationException("Disposable elevated CI runner required.");
        using(var search=new ManagementObjectSearcher(@"root\cimv2","SELECT PartOfDomain,DomainRole FROM Win32_ComputerSystem"))
        using(var rows=search.Get())
        {
            if(rows.Count!=1)throw new InvalidOperationException("Cannot establish standalone runner identity.");
            foreach(ManagementObject row in rows)
            using(row)
                if(row["PartOfDomain"] is not false||Convert.ToUInt32(row["DomainRole"]) is not (0u or 2u))
                    throw new InvalidOperationException("Refusing to create test accounts on a domain member or DC.");
        }
        var names=new List<string>();
        var parent=new DirectoryInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,
            "LBM-clientacl-"+Guid.NewGuid().ToString("N")));
        bool madeRoot=false;
        SafeAccessTokenHandle CreateClient()
        {
            string name="LBM"+Guid.NewGuid().ToString("N")[..16];
            // Only ephemeral random credentials, never emitted to stdout or persisted.
            string password="Aa9!"+Convert.ToHexString(RandomNumberGenerator.GetBytes(20))+"z";
            var info=new UserInfo1{Name=name,Password=password,Privilege=1,
                Flags=0x201,Comment="Disposable Lenovo BIOS Manager CI ACL fixture"};
            uint status=NetUserAdd(null,1,ref info,out uint field);
            if(status!=0)throw new InvalidOperationException("Native fixture user creation failed: "+status+", field "+field);
            names.Add(name);
            if(!LogonUser(name,".",password,3,0,out var token))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Fixture local token logon failed.");
            return token;
        }
        static SecurityIdentifier Sid(SafeAccessTokenHandle token)
        {
            using var identity=new WindowsIdentity(token.DangerousGetHandle());
            var principal=new WindowsPrincipal(identity);
            Assert(!principal.IsInRole(WindowsBuiltInRole.Administrator),"fixture account is not administrator");
            return identity.User??throw new InvalidOperationException("Missing fixture SID.");
        }
        try
        {
            using var tokenA=CreateClient();
            using var tokenB=CreateClient();
            var sidA=Sid(tokenA);var sidB=Sid(tokenB);
            Assert(!sidA.Equals(sidB),"fixture identities are distinct");
            var rootAcl=FirmwareReportingInfrastructure.RootAcl([sidA,sidB]);
            FirmwareReportingInfrastructure.CreateNewDirectory(parent,rootAcl);madeRoot=true;
            FirmwareReportingInfrastructure.VerifyAcl(parent,rootAcl);
            string a=Path.Combine(parent.FullName,"client-a.example.invalid");
            string b=Path.Combine(parent.FullName,"client-b.example.invalid");
            foreach(var pair in new[]{(a,sidA),(b,sidB)})
            {
                var dir=new DirectoryInfo(pair.Item1);
                var acl=FirmwareReportingInfrastructure.ChildAcl(pair.Item2);
                FirmwareReportingInfrastructure.CreateNewDirectory(dir,acl);
                FirmwareReportingInfrastructure.VerifyAcl(dir,acl);
            }
            static bool Denied(Action action)
            {
                try{action();return false;}
                catch(UnauthorizedAccessException){return true;}
                catch(IOException ex)when(ex.HResult==unchecked((int)0x80070005)){return true;}
            }
            void AsClient(SafeAccessTokenHandle token,SecurityIdentifier sid,Action action)
            {
                WindowsIdentity.RunImpersonated(token,()=>{
                    using var identity=WindowsIdentity.GetCurrent();
                    Assert(sid.Equals(identity.User)&&!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
                        "actual nonadministrator client token");
                    action();
                });
            }
            byte[] bytesA=System.Text.Encoding.UTF8.GetBytes("Inert report A");
            byte[] bytesB=System.Text.Encoding.UTF8.GetBytes("Inert report B");
            string fileA=Path.Combine(a,FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytesA)));
            string fileB=Path.Combine(b,FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytesB)));
            void Publish(string own,string sibling,string file,byte[] bytes)
            {
                Assert(Denied(()=>Directory.EnumerateFileSystemEntries(parent.FullName).ToArray()),"client cannot list reporting root");
                Assert(Denied(()=>File.WriteAllText(Path.Combine(parent.FullName,"unexpected.txt"),"fixture")),
                    "client cannot write reporting root");
                Assert(Denied(()=>Directory.CreateDirectory(Path.Combine(own,"unexpected"))),"client cannot create subfolder");
                RequireDeleteDenied(own,true,"client cannot delete its empty report folder");
                Assert(Directory.Exists(own),"denied deletion preserves own directory");
                Assert(Denied(()=>Directory.GetFiles(sibling)),"client cannot list sibling folder");
                Assert(Denied(()=>File.WriteAllText(Path.Combine(sibling,"unexpected.txt"),"fixture")),"client cannot write sibling folder");
                Assert(FirmwareReportDelivery.PublishBytes(own,bytes)==file,"unprivileged client can create and rename report");
                Assert(FirmwareReportDelivery.PublishBytes(own,bytes)==file&&File.ReadAllBytes(file).SequenceEqual(bytes),
                    "unprivileged client can repeat and read own report");
            }
            AsClient(tokenA,sidA,()=>Publish(a,b,fileA,bytesA));
            AsClient(tokenB,sidB,()=>Publish(b,a,fileB,bytesB));
            Assert(File.Exists(fileA)&&File.Exists(fileB),"both fixture reports exist");
            AsClient(tokenA,sidA,()=>{
                Assert(Denied(()=>File.ReadAllBytes(fileB)),"client A cannot read client B report");
                RequireDeleteDenied(fileB,false,"client A cannot delete client B report");
            });
            AsClient(tokenB,sidB,()=>{
                Assert(Denied(()=>File.ReadAllBytes(fileA)),"client B cannot read client A report");
                RequireDeleteDenied(fileA,false,"client B cannot delete client A report");
            });
            Assert(File.ReadAllBytes(fileA).SequenceEqual(bytesA)&&File.ReadAllBytes(fileB).SequenceEqual(bytesB),
                "administrator reads both intact reports");
        }
        finally
        {
            try{if(madeRoot)Directory.Delete(parent.FullName,true);}
            finally
            {
                var failures=new List<uint>();
                foreach(string name in names)
                {
                    uint status=NetUserDel(null,name);
                    if(status!=0)failures.Add(status);
                }
                if(failures.Count!=0)throw new InvalidOperationException("Fixture account cleanup failed: "+string.Join(",",failures));
                Console.WriteLine("PASS: removed all fixture-created local accounts");
            }
        }
    }
    private static void Assert(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException("FAIL: "+label);
        Console.WriteLine("PASS: "+label);
    }
}
