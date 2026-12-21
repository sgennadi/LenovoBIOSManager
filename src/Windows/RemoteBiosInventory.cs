using System.Globalization;
using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

// Ordinary inventory and access checks remain read-only. Explicit editing
// is isolated in RemoteSettingEditor, with fixed methods and guarded intent.
public static partial class RemoteBiosInventory
{
    private static ManagementScope Scope(string target,string ns)
    {
        using var credential=RemoteDomainSession.Acquire();
        return Scope(target,ns,credential);
    }
    private static ManagementScope Scope(string target,string ns,RemoteDomainCredential? credential)
    {
        var options=new ConnectionOptions{
            Authority=DirectoryInventoryPolicy.KerberosAuthority(target),
            Authentication=AuthenticationLevel.PacketPrivacy,
            Impersonation=ImpersonationLevel.Impersonate,
            EnablePrivileges=false,Timeout=TimeSpan.FromSeconds(25)};
        credential?.Apply(options,target);
        var scope=new ManagementScope(@"\\"+target+@"\"+ns,options);
        scope.Connect();
        return scope;
    }
    private static T[] Read<T>(ManagementScope scope,string query,int limit,Func<ManagementBaseObject,T> map)
    {
        using var search=new ManagementObjectSearcher(scope,new ObjectQuery(query),
            new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(25),ReturnImmediately=true,Rewindable=false});
        using var rows=search.Get();
        var result=new List<T>();
        foreach(ManagementBaseObject row in rows)
        {
            using(row)
            {
                if(result.Count>=limit)throw new InvalidDataException("Remote query exceeded its row limit.");
                result.Add(map(row));
            }
        }
        return result.ToArray();
    }
    private static string Text(ManagementBaseObject row,string name)
    {
        object? value=row.Properties.Cast<PropertyData>().SingleOrDefault(p=>p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))?.Value;
        string text=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
        if(text.Length>16384)throw new InvalidDataException("Remote property exceeds size limit.");
        return text;
    }
    private static int ErrorCode(Exception exception)=>exception is ManagementException management?(int)management.ErrorCode:exception.HResult;
    private static string Failure(string stage,Exception exception)
    {
        int code=ErrorCode(exception);
        return RemoteWmiDiagnostics.Describe(stage,code)+" ("+exception.GetType().Name+")";
    }
    // A lightweight status observation: authenticate, verify Windows identity,
    // and open the Lenovo namespace. No settings/password-state read or method call.
    public static DirectoryAccessObservation ProbeAccess(string target)
    {
        using var credential=RemoteDomainSession.Acquire();
        return ProbeAccessCore(target,credential);
    }
    public static async Task CheckAccessPageAsync(IEnumerable<string> targets,Action<DirectoryAccessObservation> report,CancellationToken cancellationToken)
    {
        // Snapshot the chosen domain credentials before starting the page.
        // A cancelled/closed window never acquires a newer session account.
        using var credential=RemoteDomainSession.Acquire();
        await DirectoryAccess.CheckPageAsync(targets,target=>{
            using var copy=credential?.Copy();
            return ProbeAccessCore(target,copy);
        },report,cancellationToken).ConfigureAwait(false);
    }
    public static async Task<bool> CheckAccessScopeAsync(IEnumerable<string> targets,
        Action<DirectoryAccessObservation> report,CancellationToken cancellationToken)
    {
        // One credential snapshot for every batch. No mid-sweep acquisition
        // of a newer domain session, even across a window close or cancellation.
        using var credential=RemoteDomainSession.Acquire();
        return await DirectoryAccess.CheckScopeAsync(targets,(batch,callback,token)=>
            DirectoryAccess.CheckPageAsync(batch,target=>{
                using var copy=credential?.Copy();
                return ProbeAccessCore(target,copy);
            },callback,token),report,cancellationToken).ConfigureAwait(false);
    }
    private static DirectoryAccessObservation ProbeAccessCore(string target,RemoteDomainCredential? credential)
    {
        var evidence=new RemoteDiagnostic(DateTimeOffset.UtcNow);
        DirectoryAccessObservation Result(string state,string detail)
        {
            var now=DateTimeOffset.UtcNow;
            return new(target,state,detail,now){Diagnostic=evidence with{CheckedUtc=now}};
        }
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||credential is not null&&!credential.Account.Allows(target))
        {
            evidence=evidence with{Target=RemoteCheck.Blocked};
            return Result("Not eligible","Target outside the selected credential scope. No WMI query attempted.");
        }
        evidence=evidence with{Target=RemoteCheck.Confirmed};
        string stage=@"root\cimv2: connect";
        RemoteLayer layer=RemoteLayer.WindowsWmi;
        bool identityVerified=false;
        try
        {
            var cim=Scope(target,@"root\cimv2",credential);
            evidence=evidence with{WindowsWmi=RemoteCheck.Confirmed};
            layer=RemoteLayer.Identity;stage=@"root\cimv2: query Windows identity";
            var identity=Read(cim,"SELECT Manufacturer,DNSHostName,Domain,PartOfDomain FROM Win32_ComputerSystem",1,
                x=>(Manufacturer:Text(x,"Manufacturer"),Host:Text(x,"DNSHostName"),Domain:Text(x,"Domain"),
                    Joined:Text(x,"PartOfDomain").Equals("True",StringComparison.OrdinalIgnoreCase))).Single();
            if(!DirectoryInventoryPolicy.IdentityMatches(target,identity.Host,identity.Domain,identity.Joined))
            {
                evidence=evidence with{Identity=RemoteCheck.Mismatch};
                return Result("Identity mismatch","Windows identity differs from the selected FQDN. No Lenovo namespace access attempted.");
            }
            identityVerified=true;evidence=evidence with{Identity=RemoteCheck.Confirmed};
            if(string.IsNullOrWhiteSpace(identity.Manufacturer)||identity.Manufacturer.Trim().Equals("Unknown",StringComparison.OrdinalIgnoreCase))
            {
                evidence=evidence with{Manufacturer=RemoteMaker.Unknown};
                return Result("Unknown","Windows identity authenticated, but manufacturer unavailable.");
            }
            if(!identity.Manufacturer.Trim().Equals("LENOVO",StringComparison.OrdinalIgnoreCase))
            {
                evidence=evidence with{Manufacturer=RemoteMaker.Other};
                return Result("Not Lenovo","Authenticated Windows identity; non-Lenovo manufacturer.");
            }
            evidence=evidence with{Manufacturer=RemoteMaker.Lenovo};
            layer=RemoteLayer.LenovoNamespace;stage=@"root\wmi: connect";
            _=Scope(target,@"root\wmi",credential);
            evidence=evidence with{LenovoNamespace=RemoteCheck.Confirmed};
            return Result("Online","Authenticated Windows identity and Lenovo WMI namespace opened. Full BIOS read not tested.");
        }
        catch(Exception ex)
        {
            int code=ErrorCode(ex);
            evidence=evidence.Failed(layer,stage,code);
            return Result(DirectoryAccess.ClassifyFailure(code,identityVerified),Failure(stage,ex));
        }
    }

    // A persistent fleet run uses one credential snapshot for both LDAP
    // revalidation and every WMI read, never a later session's password.
    private static string EnterpriseDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LenovoBIOSManager","Enterprise");
    public static EnterpriseInventoryStore OpenSavedInventory()
    {
        var file=Path.Combine(EnterpriseDirectory,"Inventory.sqlite");
        if(!File.Exists(file))throw new FileNotFoundException("No readable local inventory. Create a job in Computers first.");
        return EnterpriseInventoryStore.OpenReadOnly(file);
    }
    public static EnterpriseInventoryStore OpenEnterpriseStore()
    {
        string directory=EnterpriseDirectory;
        Directory.CreateDirectory(directory);
        return new EnterpriseInventoryStore(Path.Combine(directory,"Inventory.sqlite"));
    }
    // Service use does not create a database or migrate a previous schema.
    // Missing service profiles fail closed instead of using the working directory.
    public static EnterpriseInventoryStore OpenExistingServiceInventory(bool readOnly)
    {
        using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
        var sid=identity.User??throw new UnauthorizedAccessException("Service account identity unavailable.");
        if(identity.IsAnonymous||identity.IsGuest||RemoteDomainSession.Account is not null||
            sid.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid)||
            sid.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalServiceSid)||
            sid.IsWellKnown(System.Security.Principal.WellKnownSidType.NetworkServiceSid))
            throw new UnauthorizedAccessException("An explicitly configured operator account with its own profile is required; built-in service identities and alternate sessions are not supported.");
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? root=Path.GetPathRoot(profile);
        if(!Path.IsPathFullyQualified(profile)||root is not {Length:3}||root[1]!=':'||new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new InvalidOperationException("The service account requires an initialized profile on a local fixed drive.");
        string file=Path.Combine(profile,"LenovoBIOSManager","Enterprise","Inventory.sqlite");
        return readOnly?EnterpriseInventoryStore.OpenReadOnly(file):EnterpriseInventoryStore.OpenExistingWritable(file);
    }
    public static EnterpriseInventoryJob RequireEnterpriseJob(EnterpriseInventoryStore store,Guid id)
    {
        var job=store.Get(id);
        if(!job.OwnerKey.Equals(EnterpriseOwnerKey(),StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect using the original Windows operator and domain session.");
        return job;
    }
    public static async Task<EnterpriseInventoryJob> PlanEnterpriseAsync(EnterpriseInventoryStore store,string controller,
        string baseDn,string prefix,CancellationToken cancellation)
    {
        using var credential=RemoteDomainSession.Acquire();
        string owner=EnterpriseOwnerKey(credential);
        var roster=await Task.Run(()=>ActiveDirectoryInventory.ListComputersCore(controller,prefix,baseDn,credential,cancellation))
            .ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return store.Create(roster,prefix,owner,EnterpriseInventoryStore.AuthorizedTargets(roster));
    }
    public static string EnterpriseOwnerKey()
    {
        using var credential=RemoteDomainSession.Acquire();
        return EnterpriseOwnerKey(credential);
    }
    internal static string EnterpriseOwnerKey(RemoteDomainCredential? credential)
    {
        using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
        string sid=identity.User?.Value??throw new UnauthorizedAccessException("Windows identity unavailable.");
        string account=credential is null?"windows":credential.Account.Domain+"|"+credential.Account.Login.ToUpperInvariant();
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(sid+"|"+account)));
    }
    public static async Task<EnterpriseInventoryJob> RetryEnterpriseAsync(EnterpriseInventoryStore store,Guid sourceId,
        string controller,CancellationToken cancellation)
    {
        using var credential=RemoteDomainSession.Acquire();
        string owner=EnterpriseOwnerKey(credential);
        var job=store.Get(sourceId);
        if(!job.OwnerKey.Equals(owner,StringComparison.OrdinalIgnoreCase)||
            credential is not null&&!credential.Account.Domain.Equals(job.Domain,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect with the original operator and domain session.");
        if(job.Pending!=0)throw new InvalidOperationException("Finish or resume the original job before retrying.");
        var roster=await Task.Run(()=>ActiveDirectoryInventory.ListComputersCore(controller,job.Prefix,job.BaseDn,credential,cancellation))
            .ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return store.CreateRetry(sourceId,roster,owner);
    }

    public static async Task<EnterpriseInventoryProgress> RunEnterpriseAsync(EnterpriseInventoryStore store,Guid jobId,
        string controller,int parallelism,IProgress<EnterpriseInventoryProgress>? progress,CancellationToken cancellation)
    {
        using var credential=RemoteDomainSession.Acquire();
        string owner=EnterpriseOwnerKey(credential);
        var job=store.Get(jobId);
        if(!job.OwnerKey.Equals(owner,StringComparison.OrdinalIgnoreCase)||
            credential is not null&&!credential.Account.Domain.Equals(job.Domain,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect with the original operator and domain session.");
        var roster=await Task.Run(()=>ActiveDirectoryInventory.ListComputersCore(controller,job.Prefix,job.BaseDn,credential,cancellation))
            .ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return await store.RunAsync(jobId,roster,job.Prefix,owner,target=>{
            using var copy=credential?.Copy();
            return ScanCore(target,copy);
        },parallelism,progress,cancellation).ConfigureAwait(false);
    }

    public static RemoteInventoryReport Scan(string target)
    {
        using var credential=RemoteDomainSession.Acquire();
        return ScanCore(target,credential);
    }

    // The manually entered address is resolved before any credential use.
    // WMI always connects to and authenticates a domain computer FQDN.
    public static RemoteInventoryReport ScanManual(string requested,string? domainHint=null)
    {
        using var credential=RemoteDomainSession.Acquire();
        var resolved=ManualRemoteTarget.Resolve(requested,
            domainHint??Environment.GetEnvironmentVariable("USERDNSDOMAIN"),credential?.Account.Domain,
            address=>System.Net.Dns.GetHostEntry(address).HostName,host=>System.Net.Dns.GetHostAddresses(host));
        if(resolved.Target is not string target||resolved.Status!="Ready")
            return new(resolved.Status,resolved.Message,resolved.Requested)
            {Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){Target=resolved.Status=="IdentityMismatch"?RemoteCheck.Mismatch:
                resolved.Status=="Blocked"?RemoteCheck.Blocked:RemoteCheck.Unavailable}};
        var result=ScanCore(target,credential);
        return resolved.Requested.Equals(target,StringComparison.OrdinalIgnoreCase)?result:
            result with{Message="Requested "+resolved.Requested+"; Kerberos target "+target+". "+result.Message};
    }

    private static RemoteInventoryReport ScanCore(string target,RemoteDomainCredential? credential)
    {
        var evidence=new RemoteDiagnostic(DateTimeOffset.UtcNow);
        RemoteInventoryReport Result(string status,string message,Inventory? inventory=null)=>
            new(status,message,target,inventory){Diagnostic=evidence with{CheckedUtc=DateTimeOffset.UtcNow}};
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||credential is not null&&!credential.Account.Allows(target))
        {
            evidence=evidence with{Target=RemoteCheck.Blocked};
            return Result("Blocked",!DirectoryInventoryPolicy.ValidFqdn(target)?
                "A domain computer FQDN is required; no IP, UNC path or arbitrary WMI namespace.":
                "Target is outside the selected domain session. No credential sent.");
        }
        evidence=evidence with{Target=RemoteCheck.Confirmed};
        string stage=@"root\cimv2: connect (DCOM/Kerberos)";
        RemoteLayer layer=RemoteLayer.WindowsWmi;
        try
        {
            var cim=Scope(target,@"root\cimv2",credential);
            evidence=evidence with{WindowsWmi=RemoteCheck.Confirmed};
            layer=RemoteLayer.Identity;stage=@"root\cimv2: query Win32_ComputerSystem";
            var identity=Read(cim,"SELECT Manufacturer,Model,DNSHostName,Domain,PartOfDomain,SystemFamily FROM Win32_ComputerSystem",1,
                x=>(Manufacturer:Text(x,"Manufacturer"),Model:Text(x,"Model"),
                    Host:Text(x,"DNSHostName"),Domain:Text(x,"Domain"),
                    Joined:Text(x,"PartOfDomain").Equals("True",StringComparison.OrdinalIgnoreCase),
                    Family:Text(x,"SystemFamily"))).Single();
            stage="Remote identity validation and inventory assembly";
            if(!DirectoryInventoryPolicy.IdentityMatches(target,identity.Host,identity.Domain,identity.Joined))
            {
                evidence=evidence with{Identity=RemoteCheck.Mismatch};
                return Result("IdentityMismatch","Remote Windows identity did not match the selected domain computer. No vendor WMI query attempted.");
            }
            evidence=evidence with{Identity=RemoteCheck.Confirmed};
            if(!identity.Manufacturer.Trim().Equals("LENOVO",StringComparison.OrdinalIgnoreCase))
            {
                evidence=evidence with{Manufacturer=string.IsNullOrWhiteSpace(identity.Manufacturer)||
                    identity.Manufacturer.Trim().Equals("Unknown",StringComparison.OrdinalIgnoreCase)?RemoteMaker.Unknown:RemoteMaker.Other};
                return Result("NotLenovo","Remote computer is not identified as Lenovo. Vendor WMI not accessed.",
                    new Inventory(identity.Manufacturer,identity.Model,"Unknown",null,[],[],[],DateTimeOffset.UtcNow)
                    {SystemFamily=identity.Family});
            }
            evidence=evidence with{Manufacturer=RemoteMaker.Lenovo};layer=RemoteLayer.Metadata;
            var warnings=new List<string>();
            T Or<T>(Func<T> call,T fallback,string label,RemoteLayer check=RemoteLayer.Metadata)
            {
                try{return call();}
                catch(Exception ex){evidence=evidence.Failed(check,label,ErrorCode(ex));warnings.Add(Failure(label,ex));return fallback;}
            }
            string bios=Or(()=>Read(cim,"SELECT SMBIOSBIOSVersion FROM Win32_BIOS",1,x=>Text(x,"SMBIOSBIOSVersion")).Single(),"Unknown",@"root\cimv2: query Win32_BIOS");
            string product=Or(()=>Read(cim,"SELECT Version FROM Win32_ComputerSystemProduct",1,x=>Text(x,"Version")).Single(),"",@"root\cimv2: query Win32_ComputerSystemProduct");
            string[] classes=[];Setting[] settings=[];uint? password=null;
            try
            {
                var wmi=Scope(target,@"root\wmi",credential);
                evidence=evidence with{LenovoNamespace=RemoteCheck.Confirmed};
                classes=Or(()=>Read(wmi,"SELECT * FROM meta_class WHERE __CLASS LIKE 'Lenovo_%'",512,
                    x=>x.ClassPath.ClassName).Where(x=>x.StartsWith("Lenovo_",StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(),[],@"root\wmi: discover Lenovo classes");
                settings=Or(()=>{
                    int totalChars=0;
                    var raw=Read(wmi,"SELECT CurrentSetting FROM Lenovo_BiosSetting",4096,x=>{
                        string value=Text(x,"CurrentSetting");
                        totalChars=checked(totalChars+value.Length);
                        if(totalChars>262144)throw new InvalidDataException("Remote BIOS settings exceed inventory size limit.");
                        return value;
                    });
                    var result=new List<Setting>();
                    bool malformed=false;
                    foreach(string value in raw)
                    {
                        if(string.IsNullOrWhiteSpace(value))continue;
                        var setting=Codec.ParseSetting(value);
                        if(setting is null){malformed=true;warnings.Add("Unrecognized BIOS setting row.");continue;}
                        result.Add(setting);
                    }
                    evidence=evidence with{BiosSettings=malformed?RemoteCheck.Partial:result.Count>0?RemoteCheck.Confirmed:RemoteCheck.Empty};
                    return result.OrderBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ToArray();
                },[],@"root\wmi: query Lenovo_BiosSetting",RemoteLayer.BiosSettings);
                password=Or<uint?>(()=>uint.TryParse(Read(wmi,"SELECT PasswordState FROM Lenovo_BiosPasswordSettings",1,
                    x=>Text(x,"PasswordState")).Single(),NumberStyles.None,CultureInfo.InvariantCulture,out uint state)?state:null,
                    null,@"root\wmi: query Lenovo_BiosPasswordSettings");
            }
            catch(Exception ex)
            {
                var failed=evidence.LenovoNamespace==RemoteCheck.Confirmed?RemoteLayer.Metadata:RemoteLayer.LenovoNamespace;
                evidence=evidence.Failed(failed,@"root\wmi: connect / vendor inventory",ErrorCode(ex));
                warnings.Add(Failure(@"root\wmi: connect / vendor inventory",ex));
            }
            if(string.IsNullOrWhiteSpace(bios)||bios=="Unknown")warnings.Add("BIOS version unavailable.");
            if(string.IsNullOrWhiteSpace(identity.Model))warnings.Add("Model unavailable.");
            if(password is null)warnings.Add("Password state unknown.");
            if(settings.Length==0)warnings.Add("No BIOS settings returned.");
            if(classes.Length==0)warnings.Add("No Lenovo WMI classes discovered.");
            var inventory=new Inventory(identity.Manufacturer,identity.Model,bios,password,classes,settings,
                warnings.Distinct().ToArray(),DateTimeOffset.UtcNow){ProductName=product,SystemFamily=identity.Family};
            return Result(warnings.Count==0?"Complete":"Partial","Remote read-only inventory. No settings, passwords, services or firewall rules changed.",inventory);
        }
        catch(Exception ex)
        {
            evidence=evidence.Failed(layer,stage,ErrorCode(ex));
            return Result("Unavailable",Failure(stage,ex));
        }
    }
}
