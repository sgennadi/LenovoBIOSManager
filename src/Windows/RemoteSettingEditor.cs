using System.Management;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static partial class RemoteBiosInventory
{
    // Created only by an explicit edit action. Keep one credential snapshot
    // and one authenticated FQDN throughout the review and write operation.
    public static RemoteSettingSession OpenSetting(string target,Inventory reviewed,string name)=>OpenSettings(target,reviewed,[name]);

    public static RemoteSettingSession OpenSettings(string target,Inventory reviewed,IEnumerable<string> names)
    {
        var credential=RemoteDomainSession.Acquire();
        try{return new RemoteSettingSession(target,reviewed,names,credential);}
        catch{credential?.Dispose();throw;}
    }

    public sealed class RemoteSettingSession:IDisposable
    {
        private readonly RemoteDomainCredential? credential;
        private readonly string target;
        private readonly string[] names;
        private readonly ManagementScope cim,wmi;
        private bool disposed;
        private int attempted;
        public bool Attempted=>Volatile.Read(ref attempted)!=0;
        public RemoteSettingBatchSnapshot BatchSnapshot{get;}
        public RemoteSettingSnapshot Snapshot=>BatchSnapshot.For(names[0]);
        public string AuthenticationMode=>RemoteSettingEdit.Inspect(BatchSnapshot.Inventory).Mode;
        public string ChoiceSource=>DesktopSettingPolicy.IsCandidate(BatchSnapshot.Inventory)?"Embedded desktop Optional":"Firmware selection API";

        internal RemoteSettingSession(string target,Inventory reviewed,IEnumerable<string> selectedNames,RemoteDomainCredential? credential)
        {
            if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Run as administrator.");
            names=selectedNames.Take(Policy.PilotSettingCount+1).ToArray();
            if(!DirectoryInventoryPolicy.ValidFqdn(target)||names.Length==0||names.Length>Policy.PilotSettingCount||
                ProfileApplyPolicy.HasOverlappingSettings(names)||
                names.Any(name=>!reviewed.Settings.Any(s=>s.Name==name&&RemoteSettingEdit.CanReview(reviewed,s))))
                throw new InvalidDataException("Distinct supported remote settings and known password-free or existing SVP capability required.");
            this.target=target.ToLowerInvariant();this.credential=credential;
            cim=Scope(this.target,@"root\cimv2",credential);
            _=DeploymentIdentity(cim,this.target);
            wmi=Scope(this.target,@"root\wmi",credential);
            BatchSnapshot=ReadCurrent();
            if(!FleetProfileDeployment.SameInventory(reviewed,BatchSnapshot.Inventory))
                throw new InvalidDataException("Remote inventory changed; Read BIOS again.");
        }

        private DateTimeOffset Boot()
        {
            string raw=Read(cim,"SELECT LastBootUpTime FROM Win32_OperatingSystem",1,x=>Text(x,"LastBootUpTime")).Single();
            if(raw.Length!=25||raw.Contains('*'))throw new InvalidDataException("Complete remote boot timestamp required.");
            return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(raw)).ToUniversalTime();
        }

        private RemoteSettingBatchSnapshot ReadCurrent()
        {
            var identity=DeploymentIdentity(cim,target);var boot=Boot();
            var scan=ScanCore(target,credential);
            if(scan.Status!="Complete"||scan.Inventory is null||!RemoteSettingEdit.Inspect(scan.Inventory).Eligible)
                throw new InvalidDataException("Complete remote inventory with supported authentication required.");
            var reviewed=new List<RemoteReviewedChoice>();
            foreach(string name in names)
            {
                var row=scan.Inventory.Settings.Where(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if(row.Length!=1||row[0].Name!=name||!RemoteSettingEdit.CanReview(scan.Inventory,row[0]))
                    throw new InvalidDataException("Missing, unsafe or ambiguous remote setting: "+name);
                string[] choices;
                if(DesktopSettingPolicy.IsCandidate(scan.Inventory))
                    choices=DesktopOptions.Read(row[0])!.Values;
                else
                {
                    var result=Method("Lenovo_GetBiosSelections","GetBiosSelections","Item",name,true);
                    if(!Policy.Success(result.Status)||result.Choices.Length==0)
                        throw new InvalidDataException("Firmware selection API unavailable: "+name);
                    choices=result.Choices;
                }
                reviewed.Add(new(name,choices));
            }
            // Recheck every exact singleton method schema on each fresh read.
            var mode=RemoteSettingEdit.Inspect(scan.Inventory).Mode;
            _=Method("Lenovo_SetBiosSetting","SetBiosSetting","parameter","",false);
            if(mode=="Opcode")_=Method("Lenovo_WmiOpcodeInterface","WmiOpcodeInterface","parameter","",false);
            _=Method("Lenovo_SaveBiosSettings","SaveBiosSettings","parameter",mode=="Legacy"?"":null,false);
            if(identity!=DeploymentIdentity(cim,target)||boot!=Boot())
                throw new InvalidDataException("Remote identity or boot changed during read.");
            return new(target,identity.DeviceHash,boot,scan.Inventory,reviewed.ToArray());
        }

        private (string Status,string[] Choices) Method(string cls,string method,string parameter,string? value,bool invoke)
        {
            // All class/method/parameter names are fixed call sites. Querying
            // a schema never invokes the method. No fallback to arbitrary WMI.
            using var search=new ManagementObjectSearcher(wmi,new ObjectQuery("SELECT * FROM "+cls),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(25),ReturnImmediately=true,Rewindable=true});
            using var rows=search.Get();
            // Establish singleton before invoking ANY method, especially Set/Save.
            if(rows.Count!=1)throw new InvalidDataException("Expected exactly one firmware method instance.");
            foreach(ManagementObject instance in rows)
            {
                using(instance)
                {
                using var input=instance.GetMethodParameters(method);
                var fields=input?.Properties.Cast<PropertyData>().ToArray()??[];
                if(value is not null||fields.Length!=0)
                {
                    if(input is null||fields.Length!=1||!fields[0].Name.Equals(parameter,StringComparison.OrdinalIgnoreCase)||
                        fields[0].Type!=CimType.String||fields[0].IsArray)
                        throw new InvalidDataException("Unexpected firmware method schema.");
                    input[fields[0].Name]=value??"";
                }
                if(!invoke)return ("Validated",Array.Empty<string>());
                try
                {
                using var output=instance.InvokeMethod(method,input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                if(output is null)return ("No return value",Array.Empty<string>());
                if(method!="GetBiosSelections")
                {
                    var returned=output.Properties.Cast<PropertyData>().FirstOrDefault(p=>
                        p.Name.Equals("return",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("ReturnValue",StringComparison.OrdinalIgnoreCase))?.Value;
                    return (FirmwareAuthentication.Normalize(returned),Array.Empty<string>());
                }
                string status=Text(output,"return");if(status.Length==0)status=Text(output,"ReturnValue");
                object? raw=output.Properties.Cast<PropertyData>().SingleOrDefault(x=>x.Name.Equals("Selections",StringComparison.OrdinalIgnoreCase))?.Value;
                string[] choices=raw switch{string s when s.Length<=16384=>s.Split(','),string[] a when a.Length<=512=>a,_=>[]};
                return (status,choices.Where(v=>v is {Length:>0 and <=256}&&Policy.IsSafeToken(v)).Distinct(StringComparer.Ordinal).ToArray());
                }
                finally
                {
                    if(input is not null&&fields.Length==1)try{input[fields[0].Name]="";}catch{}
                }
                }
            }
            throw new InvalidDataException("Firmware method instance unavailable.");
        }

        public static string JournalParent=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "LenovoBIOSManager","RemoteAttempts");

        internal static void PrepareJournal()
        {
            if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Administrator required.");
            string common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if(string.IsNullOrWhiteSpace(common))throw new InvalidDataException("ProgramData unavailable.");
            common=Path.GetFullPath(common);
            var drive=new DriveInfo(Path.GetPathRoot(common)??throw new InvalidDataException("Missing drive."));
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Fixed local NTFS required for remote write journal.");
            string appRoot=Path.Combine(common,"LenovoBIOSManager");
            BootPathTrust.RequireTrustedCreationParent(common);
            bool missing=false;
            try{_=File.GetAttributes(appRoot);}
            catch(FileNotFoundException){missing=true;}
            catch(DirectoryNotFoundException){missing=true;}
            if(missing)FirmwareClientSetup.CreateProtected(appRoot);
            // Never take over an existing, user-writable application folder.
            BootPathTrust.RequireTrusted(appRoot);
            string parent=JournalParent;
            if(FirmwareClientSetup.NeedsDirectory(parent))FirmwareClientSetup.CreateProtected(parent);
            BootPathTrust.RequireTrusted(parent);
        }

        private static string Reserve(RemoteSettingBatchSnapshot state,Change[] changes)
        {
            PrepareJournal();
            string parent=JournalParent;
            string path=Path.Combine(parent,state.DeviceHash.ToUpperInvariant()+"-"+state.BootUtc.UtcDateTime.Ticks+".json");
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,new{Schema=2,CreatedUtc=DateTimeOffset.UtcNow,Snapshot=state,Changes=changes,
                Note="Remote write intent and backup, not proof of successful application."},Codec.Json);
            stream.Flush(true);
            // Keep the create-only intent even if later validation fails.
            return path;
        }

        private void RequireEndpoint()
        {
            var identity=DeploymentIdentity(cim,target);
            if(!identity.DeviceHash.Equals(BatchSnapshot.DeviceHash,StringComparison.OrdinalIgnoreCase)||Boot()!=BatchSnapshot.BootUtc)
                throw new InvalidDataException("Remote identity or boot changed during write.");
        }

        private sealed class AuthSession(RemoteSettingSession owner):IAuthenticatedSettingSession
        {
            public string Stage(string parameter){owner.RequireEndpoint();return owner.Method("Lenovo_SetBiosSetting","SetBiosSetting","parameter",parameter,true).Status;}
            public string Authenticate(string parameter){owner.RequireEndpoint();return owner.Method("Lenovo_WmiOpcodeInterface","WmiOpcodeInterface","parameter",parameter,true).Status;}
            public string Save(string? parameter){owner.RequireEndpoint();return owner.Method("Lenovo_SaveBiosSettings","SaveBiosSettings","parameter",parameter,true).Status;}
            public void Dispose(){}
        }

        public ApplyResult Apply(string value,string? password=null)
        {
            if(names.Length!=1)return new("Blocked","Use the reviewed batch operation.");
            var current=BatchSnapshot.Inventory.Settings.Single(s=>s.Name==names[0]);
            var result=ApplyBatch([new(names[0],RemoteSettingEdit.Current(BatchSnapshot.Inventory,current),value)],password);
            return new ApplyResult(result.Status,result.Message,result.BackupPath){AuthenticationRejected=result.AuthenticationRejected};
        }

        public ProfileApplyResult ApplyBatch(IReadOnlyList<Change> changes,string? password=null)
        {
            if(AuthenticationMode=="NoPassword"?password is not null:
                password is null||!AuthenticatedSettings.SafePassword(RemoteSettingEdit.Inspect(BatchSnapshot.Inventory),password))
                return new("Blocked","Expected supported authentication input for the selected device.",0,false);
            if(disposed||!WmiProvider.IsAdministrator()||Interlocked.Exchange(ref attempted,1)!=0)
                return new("Blocked","Remote edit session unavailable or already used.",0,false);
            using var authenticated=new AuthSession(this);
            var result=RemoteSettingBatch.Apply(BatchSnapshot,changes,password,ReadCurrent,Reserve,authenticated,()=>DateTimeOffset.UtcNow);
            if(result.BackupPath is string backup)
            {
                try
                {
                    using var stream=new FileStream(backup+".result.json",FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    JsonSerializer.Serialize(stream,result,Codec.Json);stream.Flush(true);
                }
                catch(Exception){result=result with{Message=result.Message+" Outcome journal unavailable; retain intent."};}
            }
            return result;
        }

        public void Dispose(){if(disposed)return;disposed=true;credential?.Dispose();}
    }
}
