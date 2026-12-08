using LenovoBiosManager.Core;

// Test-only stateful implementation of the existing provider/session boundaries.
// Synthetic model names and values are deliberately not a real hardware support matrix.
internal sealed class BiosSimulator : IBiosProvider
{
    internal enum Fault { None, StageRejected, AuthenticationRejected, SaveRejected, SaveThenDisconnect }
    internal const string OriginalPassword="FixtureOld1", ReplacementPassword="FixtureNew2";
    private readonly string family,mode;
    private string password=OriginalPassword;
    private readonly Dictionary<string,string[]> selections=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> current=new(StringComparer.Ordinal), staged=new(StringComparer.Ordinal);
    private Dictionary<string,string>? saved;
    private readonly List<string> calls=[];
    private string? rotationCurrent,rotationNew;
    private bool rotationType,rotationAdmin;
    internal Fault Inject{get;set;}
    internal bool IncompleteInventory{get;set;}
    internal int RejectStageNumber{get;set;}
    private int stageCount;
    internal IReadOnlyList<string> Calls=>calls;
    internal int PendingCount=>staged.Count;
    internal bool RestartPending=>saved is not null;
    internal BiosSimulator(string family,string mode)
    {
        if(family is not ("ThinkCentre" or "ThinkPad" or "ThinkStation")||
           mode is not ("None" or "Legacy" or "Opcode"))throw new ArgumentException("Unknown fixture.");
        this.family=family;this.mode=mode;
        Add("WakeOnLAN","Disable",["Disable","Enable"]);
        Add(family=="ThinkPad"?"WakeOnLANFromDock":"AfterPowerLoss",family=="ThinkPad"?"Disable":"PowerOff",
            family=="ThinkPad"?["Disable","Enable"]:["PowerOff","PowerOn","LastState"]);
        Add("BootOrder","USB HDD,NVMe",["USB HDD,NVMe","NVMe,USB HDD"]);
        void Add(string name,string value,string[] choices){current.Add(name,value);selections.Add(name,choices);}
    }
    public Inventory Scan()
    {
        string[] classes=["Lenovo_BiosSetting","Lenovo_GetBiosSelections","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_BiosPasswordSettings"];
        if(mode=="Opcode")classes=[..classes,"Lenovo_WmiOpcodeInterface"];
        if(mode=="Legacy")classes=[..classes,"Lenovo_SetBiosPassword"];
        return new("LENOVO","SIM-"+family,"SIM-BIOS-1",mode=="None"?0u:2u,classes,
            current.Select(kv=>new Setting(kv.Key,kv.Value,kv.Key+","+kv.Value)).ToArray(),
            IncompleteInventory?["Synthetic WMI enumeration failure"]:[],DateTimeOffset.UtcNow)
            {ProductName=family+" simulation",SystemFamily=family};
    }
    public string[] Selections(string name)=>selections.TryGetValue(name,out var choices)?choices.ToArray():[];
    public string Stage(string name,string value)=>StageCore(name,value,mode=="None");
    private string StageCore(string name,string value,bool authorized)
    {
        calls.Add("Stage");stageCount++;
        if(!authorized)return "Access Denied";
        if(Inject==Fault.StageRejected||RejectStageNumber==stageCount)return "System Busy";
        if(!selections.TryGetValue(name,out var choices)||!choices.Contains(value,StringComparer.Ordinal))return "Invalid Parameter";
        if(saved is not null)return "System Busy";
        staged[name]=value;return "Success";
    }
    public string Save()=>SaveCore(mode=="None");
    private string SaveCore(bool authorized)
    {
        calls.Add("Save");
        if(!authorized)return "Access Denied";
        if(Inject==Fault.SaveRejected)return "System Busy";
        if(staged.Count==0||saved is not null)return "Invalid Parameter";
        saved=new(staged,StringComparer.Ordinal);staged.Clear();
        if(Inject==Fault.SaveThenDisconnect)throw new IOException("Synthetic connection lost after Save.");
        return "Success";
    }
    internal void Reboot()
    {
        if(saved is not null)foreach(var pair in saved)current[pair.Key]=pair.Value;
        saved=null;staged.Clear();stageCount=0;
    }
    internal IAuthenticatedSettingSession Open(string requested)
    {
        if(requested!=mode||mode=="None")throw new InvalidOperationException("Unsupported simulated authentication.");
        return new Session(this);
    }
    private sealed class Session(BiosSimulator bios):IAuthenticatedSettingSession
    {
        private bool authenticated,disposed;
        public string Stage(string parameter)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var fields=parameter.Split(',');
            bool allowed=bios.mode=="Opcode"?fields.Length==2:
                fields.Length==5&&fields[2]==bios.password&&fields[3]=="ascii"&&fields[4]=="us";
            return fields.Length>=2?bios.StageCore(fields[0],fields[1],allowed):"Invalid Parameter";
        }
        public string Authenticate(string parameter)
        {
            ObjectDisposedException.ThrowIf(disposed,this);bios.calls.Add("Authenticate");
            authenticated=bios.mode=="Opcode"&&bios.Inject!=Fault.AuthenticationRejected&&
                parameter=="WmiOpcodePasswordAdmin:"+bios.password+";";
            return authenticated?"Success":"Access Denied";
        }
        public string Save(string? parameter)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            return bios.SaveCore(bios.mode=="Opcode"?authenticated&&parameter is null:parameter==bios.password+",ascii,us");
        }
        public void Dispose(){disposed=true;authenticated=false;}
    }
    // Password commands are never retained in the trace.
    internal string RotateCommand(string command)
    {
        calls.Add("PasswordStep");
        if(Inject==Fault.AuthenticationRejected)return "Access Denied";
        if(mode=="Legacy")
        {
            var p=command.Split(',');
            if(p.Length!=5||p[0]!="pap"||p[1]!=password||p[3]!="ascii"||p[4]!="us;")return "Access Denied";
            password=p[2];return "Success";
        }
        if(mode!="Opcode")return "Not Supported";
        if(command=="WmiOpcodePasswordAdmin:"+password+";"){rotationAdmin=true;return "Success";}
        if(command=="WmiOpcodePasswordType:pap;"&&(family=="ThinkPad"||rotationAdmin)){rotationType=true;return "Success";}
        if(!rotationType)return "Invalid Parameter";
        if(command.StartsWith("WmiOpcodePasswordCurrent01:",StringComparison.Ordinal)&&command.EndsWith(';'))
        {rotationCurrent=command["WmiOpcodePasswordCurrent01:".Length..^1];return rotationCurrent==password?"Success":"Access Denied";}
        if(command.StartsWith("WmiOpcodePasswordNew01:",StringComparison.Ordinal)&&command.EndsWith(';')&&rotationCurrent==password)
        {rotationNew=command["WmiOpcodePasswordNew01:".Length..^1];return "Success";}
        if(command=="WmiOpcodePasswordSetUpdate"&&rotationCurrent==password&&!string.IsNullOrEmpty(rotationNew))
        {password=rotationNew;rotationCurrent=rotationNew=null;rotationType=rotationAdmin=false;return "Success";}
        return "Invalid Parameter";
    }
}

internal static class BiosSimulatorTests
{
    internal static void Run(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"LBM-simulator-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach(string family in new[]{"ThinkCentre","ThinkPad","ThinkStation"})
            {
                var b=new BiosSimulator(family,"None");
                var change=new Change("WakeOnLAN","Disable","Enable");
                string Value()=>b.Scan().Settings.Single(s=>s.Name=="WakeOnLAN").Value;
                var result=new ChangeService(b).Apply(change,root);
                check(result.Status=="SavedPendingReboot"&&Value()=="Disable"&&b.RestartPending&&
                    b.Calls.SequenceEqual(new[]{"Stage","Save"}),family+" simulator acknowledged save is not observed change");
                b.Reboot();check(Value()=="Enable"&&!b.RestartPending,family+" simulated reboot reveals committed value");
                int before=b.Calls.Count;
                check(new ChangeService(b).Apply(change,root).Status=="Blocked"&&b.Calls.Count==before,
                    family+" stale preview blocked");
                check(new ChangeService(b).Apply(new("BootOrder","USB HDD,NVMe","NVMe,USB HDD"),root).Status=="Blocked"&&
                    b.Calls.Count==before,family+" BootOrder write denied by actual allow-list");
                foreach(string mode in new[]{"Legacy","Opcode"})
                {
                    var protectedBios=new BiosSimulator(family,mode);
                    var approved=protectedBios.Scan();
                    check(new ChangeService(protectedBios).Apply(change,root).Status=="Blocked"&&protectedBios.Calls.Count==0,
                        family+" "+mode+" password-free write blocked");
                    var applied=new AuthenticatedSettingService(protectedBios,protectedBios.Open)
                        .Apply(approved,change,BiosSimulator.OriginalPassword,root);
                    check(applied.Status=="SavedPendingReboot"&&protectedBios.RestartPending&&
                        protectedBios.Calls.SequenceEqual(mode=="Opcode"?new[]{"Stage","Authenticate","Save"}:new[]{"Stage","Save"}),
                        family+" "+mode+" actual authenticated workflow");
                    protectedBios.Reboot();
                    var rotation=PasswordRotation.Execute(PasswordRotation.Inspect(protectedBios.Scan()),
                        BiosSimulator.OriginalPassword,BiosSimulator.ReplacementPassword,protectedBios.RotateCommand);
                    check(rotation.Status=="Acknowledged"&&rotation.CompletedSteps==(mode=="Legacy"?1:family=="ThinkPad"?4:5),
                        family+" "+mode+" password command sequence");
                    var reverse=new Change("WakeOnLAN","Enable","Disable");
                    var denied=new AuthenticatedSettingService(protectedBios,protectedBios.Open)
                        .Apply(protectedBios.Scan(),reverse,BiosSimulator.OriginalPassword,root);
                    check(denied.Status==(mode=="Opcode"?"AuthenticationFailed":"StageFailed")&&!protectedBios.RestartPending,
                        family+" "+mode+" previous password rejected");
                    protectedBios.Reboot();
                    var accepted=new AuthenticatedSettingService(protectedBios,protectedBios.Open)
                        .Apply(protectedBios.Scan(),reverse,BiosSimulator.ReplacementPassword,root);
                    check(accepted.Status=="SavedPendingReboot"&&protectedBios.RestartPending,
                        family+" "+mode+" replacement password accepted in simulator");
                    check(!protectedBios.Calls.Any(c=>c.Contains("Fixture",StringComparison.Ordinal)),
                        family+" "+mode+" trace omits passwords");
                }
            }
            var pending=new BiosSimulator("ThinkCentre","None"){Inject=BiosSimulator.Fault.SaveThenDisconnect};
            var uncertain=new ChangeService(pending).Apply(new("WakeOnLAN","Disable","Enable"),root);
            check(uncertain.Status=="UnknownWriteState"&&pending.RestartPending&&pending.Calls.Count==2,
                "disconnect after save preserves uncertain committed state without retry");
            pending.Reboot();
            check(pending.Scan().Settings.Single(s=>s.Name=="WakeOnLAN").Value=="Enable","uncertain save can take effect");
            var rejected=new BiosSimulator("ThinkCentre","None"){Inject=BiosSimulator.Fault.SaveRejected};
            var failed=new ChangeService(rejected).Apply(new("WakeOnLAN","Disable","Enable"),root);
            check(failed.Status=="SaveFailed"&&rejected.PendingCount==1&&!rejected.RestartPending,
                "save failure leaves staged state, no automatic retry");
            var profileBios=new BiosSimulator("ThinkStation","None"){RejectStageNumber=2};
            var inventory=profileBios.Scan();
            var profile=SmartProfiles.Capture(inventory,"Simulator profile",["WakeOnLAN","AfterPowerLoss"]);
            profile=profile with{Settings=profile.Settings.Select(s=>s with{Desired=s.Name=="WakeOnLAN"?"Enable":"PowerOn"}).ToArray()};
            var plan=SmartProfiles.Plan(profile,inventory,profileBios.Selections);
            var profileResult=new ProfileApplyService(profileBios).Apply(profile,plan,root);
            check(profileResult.Status=="StageFailed"&&profileResult.StagedCount==1&&
                !profileResult.SaveAcknowledged&&profileBios.Calls.SequenceEqual(new[]{"Stage","Stage"}),
                "second stage failure in actual profile workflow stops before Save");
            var broken=new BiosSimulator("ThinkPad","None"){IncompleteInventory=true};
            check(new ChangeService(broken).Apply(new("WakeOnLAN","Disable","Enable"),root).Status=="Blocked"&&broken.Calls.Count==0,
                "incomplete WMI inventory blocks writes");
        }
        finally{Directory.Delete(root,true);}
    }
}
