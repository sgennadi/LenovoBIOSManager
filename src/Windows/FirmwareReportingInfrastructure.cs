using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareInfrastructureResult(string Status,string Message,int ExitCode,
    string? Share=null,string? LocalRoot=null,int FolderCount=0)
{
    public string Scope=>"Local dedicated reporting share only; no GPO, task, firmware or existing resource changes.";
}

public static class FirmwareReportingInfrastructure
{
    private static readonly SecurityIdentifier Admins=new(WellKnownSidType.BuiltinAdministratorsSid,null),
        SystemAccount=new(WellKnownSidType.LocalSystemSid,null);
    private const FileSystemRights TraverseRights=FileSystemRights.Traverse|FileSystemRights.ReadAttributes|
        FileSystemRights.ReadPermissions|FileSystemRights.Synchronize;
    private const FileSystemRights ChildRights=TraverseRights|FileSystemRights.ReadData|
        FileSystemRights.ReadExtendedAttributes|FileSystemRights.CreateFiles;

    private sealed record ShareSpec(string ReportShare,string Name,string Server,string Domain,string Controller,
        FirmwareReportingFolder[] Folders,string Destination,Action Validate,Func<IEnumerable<FirmwareReportingAccount>,bool> AccountsMatch);

    public static FirmwareInfrastructureResult Run(string planFile,string approvedHash,string existingParent,bool apply)=>
        RunCore(existingParent,apply,()=>{
            var plan=FirmwareReportingInfrastructurePolicy.Load(planFile,approvedHash,DateTimeOffset.UtcNow);
            return new(plan.ReportShare,FirmwareReportingInfrastructurePolicy.ShareName(plan),
                FirmwareReportingInfrastructurePolicy.Server(plan),plan.Domain,plan.Controller,plan.Folders,
                FirmwareReportingInfrastructurePolicy.Destination(existingParent,plan),
                ()=>FirmwareReportingInfrastructurePolicy.Validate(plan,DateTimeOffset.UtcNow),
                accounts=>FirmwareReportingInfrastructurePolicy.AccountsMatch(plan,accounts));
        });

    public static FirmwareInfrastructureResult RunProfile(string planFile,string approvedHash,string existingParent,bool apply)=>
        RunCore(existingParent,apply,()=>{
            var plan=ProfileReportingPlanner.Load(planFile,approvedHash,DateTimeOffset.UtcNow);
            return new(plan.ReportShare,ProfileReportingPlanner.ShareName(plan),ProfileReportingPlanner.Server(plan),
                plan.Domain,plan.Controller,plan.Folders,ProfileReportingPlanner.Destination(existingParent,plan),
                ()=>ProfileReportingPlanner.Validate(plan,DateTimeOffset.UtcNow),accounts=>ProfileReportingPlanner.AccountsMatch(plan,accounts));
        });

    private static FirmwareInfrastructureResult RunCore(string existingParent,bool apply,Func<ShareSpec> load)
    {
        string? share=null,root=null;int created=0;bool mutationStarted=false;
        FirmwareInfrastructureResult Result(string status,string message,int code)=>new(status,message,code,share,root,created);
        try
        {
            if(!WmiProvider.IsAdministrator())return Result("Blocked","Already elevated administrator required on the SMB server.",2);
            var plan=load();
            share=plan.ReportShare;string name=plan.Name;
            RequireServerIdentity(plan.Server,plan.Domain);
            existingParent=FirmwareReportingPlanner.ClientPath(existingParent);
            root=plan.Destination;
            string driveRoot=Path.GetPathRoot(existingParent)??"";
            var drive=new DriveInfo(driveRoot);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Dedicated protected fixed NTFS parent required.");
            BootPathTrust.RequireTrusted(existingParent);
            var accounts=ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(plan.Controller,plan.Domain,
                plan.Folders.Select(f=>f.Target));
            if(!plan.AccountsMatch(accounts))
                throw new InvalidDataException("AD computer SID changed since review.");
            RequireAbsent(root);
            var scope=new ManagementScope(@"root\Microsoft\Windows\Smb");
            scope.Connect();
            using var smb=new ManagementClass(scope,new ManagementPath("MSFT_SmbShare"),null);
            if(FindShares(scope,name).Length!=0)throw new InvalidDataException("Existing share name; never replace or modify.");
            var sids=plan.Folders.Select(f=>new SecurityIdentifier(f.ComputerSid)).ToArray();
            using var parameters=ShareParameters(smb,name,root,sids,false);
            if(!apply)return Result("ReadyForReview","Local server, AD SID roster, protected parent and unused share name checked. No writes; inspect plan before apply.",0);

            // Keep a new root administrator-only until all child ACLs are
            // in place. Existing directories and shares are never edited.
            plan.Validate();
            BootPathTrust.RequireTrusted(existingParent);
            RequireAbsent(root);
            if(FindShares(scope,name).Length!=0)throw new InvalidDataException("Share name became occupied.");
            mutationStarted=true;
            var rootDir=new DirectoryInfo(root);
            var initial=BaseAcl();
            CreateNewDirectory(rootDir,initial);
            VerifyAcl(rootDir,initial);
            foreach(var folder in plan.Folders)
            {
                string childPath=Path.Combine(root,folder.FolderName);
                RequireAbsent(childPath);
                var child=new DirectoryInfo(childPath);
                var acl=ChildAcl(new SecurityIdentifier(folder.ComputerSid));
                CreateNewDirectory(child,acl);VerifyAcl(child,acl);created++;
            }
            var rootAcl=RootAcl(sids);
            rootDir.SetAccessControl(rootAcl);VerifyAcl(rootDir,rootAcl);
            plan.Validate();
            if(!plan.AccountsMatch(
                ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(plan.Controller,plan.Domain,plan.Folders.Select(f=>f.Target))))
                throw new InvalidDataException("AD account changed during preparation.");
            CreateShare(smb,parameters);
            VerifyShare(scope,name,root,sids,false);
            return Result("Created","New isolated encrypted reporting share and per-computer folders created; test real client access before deployment.",0);
        }
        catch(Exception ex)
        {
            return Result(mutationStarted?"ReviewRequired":"Blocked",ex.GetType().Name+": "+ex.Message+
                (mutationStarted?" Partial resources may remain. Inspect locally; no automatic rollback or overwrite.":" No infrastructure writes attempted."),
                mutationStarted?3:2);
        }
    }

    private static void RequireAbsent(string path)
    {
        try{_=File.GetAttributes(path);}
        catch(FileNotFoundException){return;}
        catch(DirectoryNotFoundException){return;}
        throw new IOException("Destination already exists: "+path);
    }

    // DirectoryInfo.Create can succeed for a directory another process just
    // created. CreateDirectoryW instead requires an exclusive new directory.
    internal static void CreateNewDirectory(DirectoryInfo directory,DirectorySecurity acl)
    {
        byte[] descriptor=acl.GetSecurityDescriptorBinaryForm();
        var handle=GCHandle.Alloc(descriptor,GCHandleType.Pinned);
        try
        {
            var attributes=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor=handle.AddrOfPinnedObject(),InheritHandle=0};
            if(!CreateDirectory(directory.FullName,ref attributes))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot exclusively create directory: "+directory.FullName);
        }
        finally{handle.Free();}
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }
    [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path,ref SecurityAttributes attributes);

    internal static DirectorySecurity BaseAcl()
    {
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);acl.SetOwner(Admins);
        foreach(var sid in new[]{Admins,SystemAccount})
            acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        return acl;
    }
    internal static DirectorySecurity RootAcl(SecurityIdentifier[] clients)
    {
        var acl=BaseAcl();
        foreach(var sid in clients)acl.AddAccessRule(new FileSystemAccessRule(sid,TraverseRights,AccessControlType.Allow));
        return acl;
    }
    internal static DirectorySecurity ChildAcl(SecurityIdentifier sid)
    {
        var acl=BaseAcl();
        acl.AddAccessRule(new FileSystemAccessRule(sid,ChildRights,AccessControlType.Allow));
        // Client Modify is inherited by files only, never by subdirectories.
        acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.Modify,
            InheritanceFlags.ObjectInherit,PropagationFlags.InheritOnly,AccessControlType.Allow));
        return acl;
    }
    private static string[] Rules(FileSystemSecurity acl)=>acl.GetAccessRules(true,true,typeof(SecurityIdentifier))
        .OfType<FileSystemAccessRule>().Select(r=>$"{r.IdentityReference.Value}|{(int)r.FileSystemRights}|{r.AccessControlType}|{r.InheritanceFlags}|{r.PropagationFlags}|{r.IsInherited}")
        .OrderBy(s=>s,StringComparer.Ordinal).ToArray();
    internal static void VerifyAcl(DirectoryInfo dir,DirectorySecurity expected)
    {
        if((dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Directory redirected or offline.");
        var actual=dir.GetAccessControl(AccessControlSections.Owner|AccessControlSections.Access);
        if(!actual.AreAccessRulesProtected||actual.GetOwner(typeof(SecurityIdentifier))?.Value!=Admins.Value||
            !Rules(actual).SequenceEqual(Rules(expected)))
            throw new UnauthorizedAccessException("Directory ACL readback differs: "+dir.FullName);
    }

    private static void RequireServerIdentity(string target,string domain)
    {
        using var search=new ManagementObjectSearcher(@"root\cimv2",
            "SELECT DNSHostName,Domain,PartOfDomain,DomainRole FROM Win32_ComputerSystem");
        using var rows=search.Get();int count=0;bool match=false;
        foreach(ManagementObject row in rows)
        using(row)
        {
            count++;
            match=DirectoryInventoryPolicy.IdentityMatches(target,Convert.ToString(row["DNSHostName"]),
                Convert.ToString(row["Domain"]),row["PartOfDomain"] is true)&&
                string.Equals(Convert.ToString(row["Domain"]),domain,StringComparison.OrdinalIgnoreCase)&&
                Convert.ToUInt32(row["DomainRole"])==3; // member server; never a DC/workstation
        }
        if(count!=1||!match)throw new InvalidDataException("Run on the explicitly named domain member file server; aliases and DCs are not supported.");
    }

    // Shared native boundary; production uses reviewed domain SIDs and a
    // persistent share. CI exercises it with an isolated temporary share.
    internal static ManagementBaseObject ShareParameters(ManagementClass smb,string name,string root,
        SecurityIdentifier[] clients,bool temporary)
    {
        var parameters=smb.GetMethodParameters("CreateShare");
        try
        {
            parameters["Name"]=name;
            parameters["ScopeName"]="*";
            parameters["Path"]=root;
            parameters["Description"]="Lenovo BIOS Manager reporting";
            parameters["ConcurrentUserLimit"]=0u;
            parameters["FolderEnumerationMode"]=0u;
            parameters["CachingMode"]=0u;
            parameters["Temporary"]=temporary;
            parameters["ContinuouslyAvailable"]=false;
            parameters["EncryptData"]=true;
            parameters["SecurityDescriptor"]="D:P(A;;0x1f01ff;;;SY)(A;;0x1f01ff;;;BA)"+
                string.Concat(clients.Select(s=>"(A;;0x1301bf;;;"+s.Value+")"));
            return parameters;
        }
        catch{parameters.Dispose();throw;}
    }
    internal static void CreateShare(ManagementClass smb,ManagementBaseObject parameters)
    {
        using var result=smb.InvokeMethod("CreateShare",parameters,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(60)});
        if(result is null||Convert.ToUInt32(result["ReturnValue"])!=0)
            throw new InvalidDataException("Native SMB share creation did not report success.");
    }
    internal static void VerifyShare(ManagementScope scope,string name,string root,SecurityIdentifier[] sids,bool temporary)
    {
        var found=FindShares(scope,name);
        if(found.Length!=1||!found[0].Path.Equals(root,StringComparison.OrdinalIgnoreCase)||
            !found[0].Encrypted||found[0].Temporary!=temporary||found[0].Enumeration!=0||found[0].Caching!=0||
            !ShareAclMatches(found[0].Descriptor,sids))
            throw new InvalidDataException("Created share settings or ACL could not be verified.");
    }

    internal sealed record ShareInfo(string Path,bool Encrypted,bool Temporary,uint Enumeration,uint Caching,string Descriptor);
    internal static ShareInfo[] FindShares(ManagementScope scope,string name)
    {
        using var search=new ManagementObjectSearcher(scope,new ObjectQuery(
            "SELECT Path,EncryptData,Temporary,FolderEnumerationMode,CachingMode,SecurityDescriptor FROM MSFT_SmbShare WHERE Name='"+name+"'"));
        using var rows=search.Get();var found=new List<ShareInfo>();
        foreach(ManagementObject row in rows)
        using(row)
        {
            found.Add(new(Convert.ToString(row["Path"])??"",row["EncryptData"] is true,row["Temporary"] is true,
                Convert.ToUInt32(row["FolderEnumerationMode"]),Convert.ToUInt32(row["CachingMode"]),
                Convert.ToString(row["SecurityDescriptor"])??""));
            if(found.Count>1)break;
        }
        return found.ToArray();
    }

    private static bool ShareAclMatches(string descriptor,SecurityIdentifier[] targets)
    {
        var dacl=new RawSecurityDescriptor(descriptor).DiscretionaryAcl;
        if(dacl is null||dacl.Count!=targets.Length+2)return false;
        var rights=targets.ToDictionary(s=>s.Value,_=>0x1301bf,StringComparer.Ordinal);
        rights.Add(Admins.Value,0x1f01ff);rights.Add(SystemAccount.Value,0x1f01ff);
        foreach(GenericAce item in dacl)
        {
            if(item is not CommonAce ace||ace.AceQualifier!=AceQualifier.AccessAllowed||ace.AceFlags!=AceFlags.None||
                !rights.Remove(ace.SecurityIdentifier.Value,out int mask)||ace.AccessMask!=mask)return false;
        }
        return rights.Count==0;
    }
}
