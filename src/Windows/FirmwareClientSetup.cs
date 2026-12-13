using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareClientSetupResult(string Status,string Message,int ExitCode,string? Target=null,
    string? TaskName=null,string? Spool=null,string? Attempts=null,int CreatedDirectories=0)
{
    public string Scope=>"Local reporting setup only; never stages, flashes, reboots or modifies GPO.";
}

public static class FirmwareClientSetup
{
    private const int ValidateOnly=1,CreateOnly=2,IgnoreRegistrationTriggers=32,ServiceAccount=5;
    private const string TaskAcl="D:P(A;;GA;;;SY)(A;;GA;;;BA)";

    public static FirmwareClientSetupResult Run(string planPath,string planHash,string cliHash,bool apply)
    {
        string? target=null,task=null,spool=null,attempts=null;int created=0;bool mutation=false;
        object? service=null,folder=null,validation=null,registered=null;
        FirmwareClientSetupResult Result(string status,string message,int code)=>
            new(status,message,code,target,task,spool,attempts,created);
        try
        {
            if(!WmiProvider.IsAdministrator())return Result("Blocked","Already elevated administrator or SYSTEM required.",2);
            if(!WimReadiness.IsSha256(cliHash))return Result("Blocked","Independently approved installed CLI SHA-256 required.",2);
            var plan=FirmwareReportingInfrastructurePolicy.Load(planPath,planHash,DateTimeOffset.UtcNow);
            var spec=FirmwareClientSetupPolicy.Rebuild(plan,DateTimeOffset.UtcNow);
            task=spec.TaskName;spool=spec.Spool;
            RequireLocalFile(spec.JobPath);
            var job=FirmwareWaveJobs.LoadForReporting(spec.JobPath,plan.JobSha256,DateTimeOffset.UtcNow);
            var local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
            var selected=FirmwareClientSetupPolicy.Select(plan,job,local);
            if(selected is null)return Result("NotTargeted","Outside selected reporting wave; no infrastructure writes.",0);
            string sid=plan.Folders.Single(f=>f.Target==selected.Target).ComputerSid;
            void CheckAccount()
            {
                var accounts=ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(plan.Controller,plan.Domain,[selected.Target]);
                if(accounts.Length!=1||accounts[0].Target!=selected.Target||accounts[0].Sid!=sid)
                    throw new InvalidDataException("AD computer account differs from reviewed SID.");
            }
            CheckAccount();

            RequireLocalFile(spec.Executable);
            string binaryDirectory=Path.GetDirectoryName(spec.Executable)!;
            if(new DirectoryInfo(binaryDirectory).EnumerateFileSystemInfos().Take(2).Count()!=1)
                throw new InvalidDataException("Use a dedicated protected directory containing only the reviewed single-file CLI.");
            using var exe=new FileStream(spec.Executable,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(exe.Length is <=0 or >1024L*1024*1024||
                !Convert.ToHexString(SHA256.HashData(exe)).Equals(cliHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Installed CLI differs from approved digest.");
            string common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if(string.IsNullOrWhiteSpace(common))throw new InvalidDataException("ProgramData unavailable.");
            attempts=FirmwareReportingPlanner.ClientPath(Path.Combine(common,"LenovoBIOSManager","FirmwareAttempts"));
            if(FirmwareClientSetupPolicy.Within(spool,attempts)||FirmwareClientSetupPolicy.Within(attempts,spool)||
                FirmwareClientSetupPolicy.Within(attempts,spec.JobPath)||FirmwareClientSetupPolicy.Within(attempts,spec.Executable)||
                FirmwareClientSetupPolicy.Within(binaryDirectory,attempts))
                throw new InvalidDataException("Attempt journal, job, binaries and spool must be separate.");
            bool needsSpool=NeedsDirectory(spool),needsAttempts=NeedsDirectory(attempts);
            // Task Scheduler validates the reconstructed XML without registering it.
            var comType=Type.GetTypeFromProgID("Schedule.Service",throwOnError:true)!;
            service=Activator.CreateInstance(comType)??throw new InvalidOperationException("Task Scheduler unavailable.");
            dynamic scheduler=service;scheduler.Connect();
            folder=scheduler.GetFolder(@"\");
            dynamic taskFolder=folder;
            validation=ValidateNewTask(folder!,spec);
            if(!apply)return Result("ReadyForReview","Pinned plan, executable, job, local hardware, AD SID, directory prerequisites and task syntax checked. No writes.",0);
            FirmwareReportingInfrastructurePolicy.Validate(plan,DateTimeOffset.UtcNow);
            var fresh=RemoteBiosInventory.ReadLocalFirmwareDevice();
            if(FirmwareClientSetupPolicy.Select(plan,job,fresh)?.Target!=selected.Target)
                throw new InvalidDataException("Local identity changed during setup.");
            CheckAccount();
            RequireNewTask(taskFolder,spec.TaskName);
            // Revalidate paths. New directories are exclusively created with
            // the exact protected ACL. Existing suitable directories are reused.
            needsSpool=NeedsDirectory(spool);needsAttempts=NeedsDirectory(attempts);
            mutation=true;
            if(needsSpool){CreateProtected(spool);created++;}
            if(needsAttempts){CreateProtected(attempts);created++;}
            FirmwareReportingInfrastructurePolicy.Validate(plan,DateTimeOffset.UtcNow);
            RequireLocalFile(spec.Executable);RequireLocalFile(spec.JobPath);
            // No CREATE_OR_UPDATE and no explicit Run. The reporting schedule
            // may become due immediately according to Task Scheduler settings.
            registered=CreateNewReportingTask(folder!,spec);
            if(registered is null)throw new InvalidDataException("Task registration result missing.");
            dynamic actual=registered;
            if((string)actual.Path!="\\"+spec.TaskName||!(bool)actual.Enabled)
                throw new InvalidDataException("Task registration readback differs.");
            return Result("Created","Protected directories ready and new reporting task registered. Test publication under SYSTEM before production.",0);
        }
        catch(Exception ex)
        {
            return Result(mutation?"ReviewRequired":"Blocked",ex.GetType().Name+": "+ex.Message+
                (mutation?" Partial local resources may remain; inspect without automatic overwrite or rollback.":" No setup writes attempted."),
                mutation?3:2);
        }
        finally{Release(registered);Release(validation);Release(folder);Release(service);}
    }

    public static FirmwareClientSetupResult RunProfile(string planPath,string planHash,string cliHash,bool apply)
    {
        string? target=null,task=null,spool=null;int created=0;bool mutation=false;
        object? service=null,folder=null,validation=null,registered=null;
        FirmwareClientSetupResult Result(string status,string message,int code)=>new(status,message,code,target,task,spool,null,created);
        try
        {
            if(!WmiProvider.IsAdministrator()||!WimReadiness.IsSha256(cliHash))
                return Result("Blocked","Administrator/SYSTEM and independently approved CLI hash required.",2);
            var plan=ProfileReportingPlanner.Load(planPath,planHash,DateTimeOffset.UtcNow);
            var spec=ProfileReportingPlanner.Rebuild(plan,DateTimeOffset.UtcNow);
            task=spec.TaskName;spool=spec.Spool;
            RequireLocalFile(spec.JobPath);
            using var manifestInput=new FileStream(spec.JobPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            var manifest=FleetProfileDeployment.LoadApproved(manifestInput,plan.ManifestSha256);
            var identity=RemoteBiosInventory.DeploymentIdentity(new System.Management.ManagementScope(@"root\cimv2"));
            target=identity.Target;
            var selected=ProfileReportingPlanner.Select(plan,manifest,target,identity.DeviceHash);
            if(selected is null)return Result("NotTargeted","Outside profile reporting roster. No setup writes.",0);
            void CheckIdentity()
            {
                if(RemoteBiosInventory.DeploymentIdentity(new System.Management.ManagementScope(@"root\cimv2"))!=identity)
                    throw new InvalidDataException("Local device identity changed.");
                var accounts=ActiveDirectoryInventory.ResolveFirmwareReportingAccounts(plan.Controller,plan.Domain,[selected.Target]);
                if(accounts.Length!=1||!string.Equals(accounts[0].Target,selected.Target,StringComparison.OrdinalIgnoreCase)||
                    accounts[0].Sid!=selected.ComputerSid)
                    throw new InvalidDataException("AD computer account changed.");
            }
            CheckIdentity();
            RequireLocalFile(spec.Executable);
            string binaryDirectory=Path.GetDirectoryName(spec.Executable)!;
            if(new DirectoryInfo(binaryDirectory).EnumerateFileSystemInfos().Take(2).Count()!=1)
                throw new InvalidDataException("Dedicated protected directory containing only the reviewed single-file CLI required.");
            using var exe=new FileStream(spec.Executable,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(exe.Length is <=0 or >1024L*1024*1024||
                !Convert.ToHexString(SHA256.HashData(exe)).Equals(cliHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Installed CLI differs from approved digest.");
            bool needsSpool=NeedsDirectory(spool);
            var comType=Type.GetTypeFromProgID("Schedule.Service",throwOnError:true)!;
            service=Activator.CreateInstance(comType)??throw new InvalidOperationException("Task Scheduler unavailable.");
            dynamic scheduler=service;scheduler.Connect();folder=scheduler.GetFolder(@"\");
            validation=ValidateNewTask(folder!,spec);
            if(!apply)return Result("ReadyForReview","Pinned manifest, CLI, AD account, local identity and task syntax checked. No writes.",0);
            ProfileReportingPlanner.Validate(plan,DateTimeOffset.UtcNow);
            CheckIdentity();RequireNewTask(folder!,spec.TaskName);
            needsSpool=NeedsDirectory(spool);
            mutation=true;
            if(needsSpool){CreateProtected(spool);created++;}
            ProfileReportingPlanner.Validate(plan,DateTimeOffset.UtcNow);
            RequireLocalFile(spec.Executable);RequireLocalFile(spec.JobPath);
            registered=CreateNewReportingTask(folder!,spec);
            if(registered is null)throw new InvalidDataException("Task registration result missing.");
            dynamic actual=registered;
            if((string)actual.Path!="\\"+spec.TaskName||!(bool)actual.Enabled)
                throw new InvalidDataException("Task registration readback differs.");
            return Result("Created","Protected spool and new profile reporting task ready. Verify publication under SYSTEM.",0);
        }
        catch(Exception ex)
        {
            return Result(mutation?"ReviewRequired":"Blocked",ex.GetType().Name+": "+ex.Message+
                (mutation?" Partial resources may remain; inspect locally.":" No setup writes attempted."),mutation?3:2);
        }
        finally{Release(registered);Release(validation);Release(folder);Release(service);}
    }

    private static void FixedNtfs(string path)
    {
        var drive=new DriveInfo(Path.GetPathRoot(path)??throw new InvalidDataException("Missing drive."));
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Fixed local NTFS required.");
    }
    internal static void RequireLocalFile(string path)
    {
        FixedNtfs(path);
        BootPathTrust.RequireTrusted(Path.GetDirectoryName(path)!,Path.GetFileName(path));
    }
    internal static bool NeedsDirectory(string path)
    {
        FixedNtfs(path);
        string parent=Path.GetDirectoryName(path)??throw new InvalidDataException("Dedicated child directory required.");
        BootPathTrust.RequireTrusted(parent);
        try{_=File.GetAttributes(path);}
        catch(FileNotFoundException){return true;}
        // An existing directory must match the exact protected ACL; no ACL repair.
        FirmwareReportingInfrastructure.VerifyAcl(new DirectoryInfo(path),FirmwareReportingInfrastructure.BaseAcl());
        BootPathTrust.RequireTrusted(path);return false;
    }
    internal static void CreateProtected(string path)
    {
        var dir=new DirectoryInfo(path);var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(dir,acl);
        FirmwareReportingInfrastructure.VerifyAcl(dir,acl);
        BootPathTrust.RequireTrusted(path);
    }
    // Shared by setup and native integration. Validation-only must never
    // register, update, start, enable or remove a task.
    internal static object? ValidateNewTask(object folder,FirmwareClientSetupSpec spec)
    {
        dynamic native=folder;
        RequireNewTask(native,spec.TaskName);
        return native.RegisterTask(spec.TaskName,TaskXmlForCom(spec.TaskXml),ValidateOnly,"SYSTEM",null,ServiceAccount,null);
    }

    // Internal boundary. Production passes only a rebuilt reviewed spec.
    internal static object? CreateNewReportingTask(object folder,FirmwareClientSetupSpec spec)
    {
        dynamic native=folder;
        RequireNewTask(native,spec.TaskName);
        return native.RegisterTask(spec.TaskName,TaskXmlForCom(spec.TaskXml),CreateOnly|IgnoreRegistrationTriggers,
            "SYSTEM",null,ServiceAccount,TaskAcl);
    }

    // RegisterTask receives Unicode BSTR, not the exported UTF-8 bytes.
    internal static string TaskXmlForCom(string xml)
    {
        const string declaration="<?xml version=\"1.0\" encoding=\"utf-8\"?>\n";
        return xml.StartsWith(declaration,StringComparison.Ordinal)?xml[declaration.Length..]:xml;
    }

    internal static void RequireNewTask(dynamic folder,string name)
    {
        object? existing=null;
        try{existing=folder.GetTask(name);}
        // COM interop maps HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) to FileNotFoundException on .NET.
        catch(Exception ex)when((ex is COMException or FileNotFoundException)&&ex.HResult==unchecked((int)0x80070002)){return;}
        finally{Release(existing);}
        throw new InvalidDataException("Existing task name; never replace or update.");
    }
    private static void Release(object? item)
    {
        if(item is not null&&Marshal.IsComObject(item))
            try{Marshal.ReleaseComObject(item);}catch(InvalidComObjectException){}
    }
}
