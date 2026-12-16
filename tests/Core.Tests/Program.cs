using LenovoBiosManager.Core;

var valid = new Inventory("LENOVO","Test model","TEST",0,["Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_GetBiosSelections"],[new("WakeOnLAN","Disable","WakeOnLAN,Disable")],[],DateTimeOffset.UtcNow);
var change = new Change("WakeOnLAN","Disable","Enable");
string[] choices = ["Enable","Disable"];
int tests = 0;
void Check(bool condition,string label){if(!condition)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);tests++;}
Check(Codec.ParseSetting("BootOrder,USB:HDD,other")?.Value=="USB:HDD,other","preserve comma-containing values");
Check(Codec.ParseSetting("invalid")==null,"reject malformed row");
Check(BiosSettingHelp.Describe("WakeOnLAN").Contains("network wake"),"BIOS help describes known setting");
Check(BiosSettingHelp.DescribeValue("AfterPowerLoss","Last State").Contains("before the outage"),"BIOS help interprets known power choice");
Check(BiosSettingHelp.DescribeValue("SecureBoot","Custom")==BiosSettingHelp.UnknownValue,"unknown choice is not guessed");
Check(BiosSettingHelp.DescribeValue("UnrecognizedFeature","Enable")==BiosSettingHelp.UnknownValue,"unknown setting is not guessed");
Check(!Policy.IsPilotSetting("SecureBoot"),"descriptive help does not authorize firmware writes");
var numLockFixture=valid with{Settings=[new("BootUpNumLockStatus","On","BootUpNumLockStatus,On")]};
var numLockChange=new Change("BootUpNumLockStatus","On","Off");
Check(Policy.Validate(numLockFixture,numLockChange,["On","Off"]) is null,"documented NumLock change allowed");
Check(Policy.Validate(numLockFixture,numLockChange with{Desired="Enable"},["On","Enable"])!=null,"undocumented NumLock value blocked");
Check(Policy.Validate(numLockFixture,numLockChange,["On"])!=null,"NumLock still requires device-reported choice");
var optionKeysFixture=valid with{Settings=[new("OptionKeysDisplay","Enabled","OptionKeysDisplay,Enabled")]};
Check(Policy.Validate(optionKeysFixture,new("OptionKeysDisplay","Enabled","Disabled"),["Enabled","Disabled"]) is null,
    "documented option-key display change allowed");
Check(!Policy.IsPilotSetting("FastBoot")&&!Policy.IsPilotSetting("USBBootSupport")&&!Policy.IsPilotSetting("NumLock"),
    "no guessed names or boot-path changes added");
Check(SmartProfiles.CaptureCandidates(numLockFixture).Length==1&&
    SmartProfiles.CaptureCandidates(numLockFixture with{Settings=[new("BootUpNumLockStatus","Enabled","BootUpNumLockStatus,Enabled")]}).Length==0,
    "profile capture respects documented value vocabulary");
Check(BiosSettingHelp.DescribeValue("OptionKeysDisplay","Disabled").Contains("keys remain functional"),"option keys help explains display only");

Check(!System.Text.Json.JsonSerializer.Serialize(valid.Settings[0]).Contains("Description"),"BIOS help does not alter exported inventory schema");
var remoteNow=DateTimeOffset.UtcNow;
var remoteFixture=new RemoteSettingSnapshot("pc.example.invalid",new string('A',64),remoteNow.AddHours(-1),valid,choices);
var remoteEditCalls=new List<string>();
RemoteSettingSnapshot RemoteRead(){remoteEditCalls.Add("read");return remoteFixture;}
string RemoteReserve(RemoteSettingSnapshot state,Change requested){remoteEditCalls.Add("reserve");return "fixture";}
string RemoteStage(Change requested){remoteEditCalls.Add("stage");return "Success";}
string RemoteSave(){remoteEditCalls.Add("save");return "Success";}
DateTimeOffset RemoteClock()=>remoteNow;
Check(RemoteSettingEdit.Apply(remoteFixture,change,RemoteRead,RemoteReserve,RemoteStage,RemoteSave,RemoteClock).Status=="SavedPendingReboot"&&
    remoteEditCalls.SequenceEqual(new[]{"read","reserve","read","stage","save"}),"remote apply uses fresh reads and durable intent before Set/Save");
remoteEditCalls.Clear();
Check(RemoteSettingEdit.Apply(remoteFixture,change,()=>remoteFixture with{BootUtc=remoteNow},RemoteReserve,RemoteStage,RemoteSave,RemoteClock).Status=="Blocked"&&remoteEditCalls.Count==0,
    "remote apply blocks changed boot before intent");
Check(RemoteSettingEdit.Apply(remoteFixture,change,()=>remoteFixture with{DeviceHash=new string('B',64)},RemoteReserve,RemoteStage,RemoteSave,RemoteClock).Status=="Blocked",
    "remote apply blocks changed UUID");
Check(RemoteSettingEdit.Apply(remoteFixture,change,RemoteRead,(_,_)=>throw new IOException(),RemoteStage,RemoteSave,RemoteClock).Status=="Blocked"&&
    !remoteEditCalls.Contains("stage"),"remote apply requires successful reservation");
remoteEditCalls.Clear();
Check(RemoteSettingEdit.Apply(remoteFixture,change,RemoteRead,RemoteReserve,_=>"Access Denied",RemoteSave,RemoteClock).Status=="StageFailed"&&
    !remoteEditCalls.Contains("save"),"remote failed Set never saves");
Check(RemoteSettingEdit.Reason(remoteFixture with{Inventory=valid with{PasswordState=2}},change,remoteNow)!=null,"remote pilot blocks unknown protected BIOS capability");
var remoteAuthFixture=remoteFixture with{Inventory=valid with{PasswordState=2,ProductName="ThinkCentre Test",Classes=[..valid.Classes,"Lenovo_WmiOpcodeInterface"]}};
Check(RemoteSettingEdit.Reason(remoteAuthFixture,change,remoteNow)==null,"remote pilot allows supported existing SVP");
remoteEditCalls.Clear();
Check(RemoteSettingEdit.Apply(remoteAuthFixture,change,RemoteRead,RemoteReserve,RemoteStage,RemoteSave,RemoteClock).Status=="Blocked"&&remoteEditCalls.Count==0,"password-free remote engine cannot write protected BIOS");
using(var remoteAuthSession=new RemoteEditAuthFixture())
{
    var outcome=RemoteSettingEdit.ApplyAuthenticated(remoteAuthFixture,change,"TestOnly1",()=>remoteAuthFixture,RemoteReserve,remoteAuthSession,RemoteClock);
    Check(outcome.Status=="SavedPendingReboot"&&remoteAuthSession.Calls.SequenceEqual(new[]{"stage","auth","save"}),"remote authenticated opcode sequence");
}
using(var remoteAuthSession=new RemoteEditAuthFixture{Reject=true})
{
    var outcome=RemoteSettingEdit.ApplyAuthenticated(remoteAuthFixture,change,"TestOnly1",()=>remoteAuthFixture,RemoteReserve,remoteAuthSession,RemoteClock);
    Check(outcome.AuthenticationRejected&&remoteAuthSession.Calls.SequenceEqual(new[]{"stage","auth"})&&!outcome.Message.Contains("TestOnly1"),"remote rejected SVP stops before Save and redacts password");
}
Check(RemoteSettingEdit.Reason(remoteFixture,change,remoteNow.AddMinutes(11))!=null,"remote pilot blocks stale review");
var remoteBatchTime=DateTimeOffset.UtcNow;
var remoteBatchInventory=valid with{CapturedAt=remoteBatchTime,Settings=[valid.Settings[0],
    new("BootUpNumLockStatus","On","BootUpNumLockStatus,On"),new("OptionKeysDisplay","Enabled","OptionKeysDisplay,Enabled")]};
var remoteBatchState=new RemoteSettingBatchSnapshot("batch.example.invalid",new string('C',64),remoteBatchTime.AddHours(-1),
    remoteBatchInventory,[new("WakeOnLAN",choices),new("BootUpNumLockStatus",["On","Off"]),new("OptionKeysDisplay",["Enabled","Disabled"])]);
Change[] remoteBatchChanges=[change,numLockChange,new("OptionKeysDisplay","Enabled","Disabled")];
Check(RemoteSettingBatch.CanReview(remoteBatchInventory,remoteBatchInventory.Settings)&&
    RemoteSettingBatch.Reason(remoteBatchState,remoteBatchChanges,remoteBatchTime) is null,"remote batch independent reviewed settings");
int remoteBatchReserves=0;
string RemoteBatchReserve(RemoteSettingBatchSnapshot state,Change[] requested){remoteBatchReserves++;return "fixture";}
using(var remoteBatchSession=new RemoteEditAuthFixture())
{
    var outcome=RemoteSettingBatch.Apply(remoteBatchState,remoteBatchChanges,null,()=>remoteBatchState,
        RemoteBatchReserve,remoteBatchSession,()=>remoteBatchTime);
    Check(outcome.StagedCount==3&&outcome.SaveAcknowledged&&remoteBatchReserves==1&&
        remoteBatchSession.Calls.SequenceEqual(new[]{"stage","stage","stage","save"}),"remote batch one intent and one Save");
}
using(var remoteBatchSession=new RemoteEditAuthFixture{FailStage=2})
{
    var outcome=RemoteSettingBatch.Apply(remoteBatchState,remoteBatchChanges,null,()=>remoteBatchState,
        RemoteBatchReserve,remoteBatchSession,()=>remoteBatchTime);
    Check(outcome.Status=="StageFailed"&&outcome.StagedCount==1&&!outcome.SaveAcknowledged&&
        remoteBatchSession.Calls.SequenceEqual(new[]{"stage","stage"}),"remote batch stops after rejected second stage");
}
var remoteBatchProtected=remoteBatchState with{Inventory=remoteBatchInventory with{PasswordState=2,
    ProductName="ThinkCentre Test",Classes=[..remoteBatchInventory.Classes,"Lenovo_WmiOpcodeInterface"]}};
using(var remoteBatchSession=new RemoteEditAuthFixture())
{
    var outcome=RemoteSettingBatch.Apply(remoteBatchProtected,remoteBatchChanges,"TestOnly1",()=>remoteBatchProtected,
        RemoteBatchReserve,remoteBatchSession,()=>remoteBatchTime);
    Check(outcome.SaveAcknowledged&&remoteBatchSession.Calls.SequenceEqual(new[]{"stage","stage","stage","auth","save"}),"remote batch authenticates once");
}
using(var remoteBatchSession=new RemoteEditAuthFixture{Reject=true})
{
    var outcome=RemoteSettingBatch.Apply(remoteBatchProtected,remoteBatchChanges,"TestOnly1",()=>remoteBatchProtected,
        RemoteBatchReserve,remoteBatchSession,()=>remoteBatchTime);
    Check(outcome.AuthenticationRejected&&!outcome.SaveAcknowledged&&!outcome.Message.Contains("TestOnly1")&&
        remoteBatchSession.Calls.SequenceEqual(new[]{"stage","stage","stage","auth"}),"remote batch auth refusal skips Save");
}
using(var remoteBatchSession=new RemoteEditAuthFixture())
{
    int before=remoteBatchReserves;
    var outcome=RemoteSettingBatch.Apply(remoteBatchState,remoteBatchChanges,null,()=>remoteBatchState with{DeviceHash=new string('D',64)},
        RemoteBatchReserve,remoteBatchSession,()=>remoteBatchTime);
    Check(outcome.Status=="Blocked"&&remoteBatchReserves==before&&remoteBatchSession.Calls.Count==0,"remote batch blocks changed fingerprint");
}
Check(RemoteSettingBatch.Reason(remoteBatchState,[change,change],remoteBatchTime)!=null,"remote batch rejects duplicate change");
Check(RemoteSettingBatch.Reason(remoteBatchState,[change with{Desired="Unknown"}],remoteBatchTime)!=null,"remote batch rejects unreported value");
Check(ProfileApplyPolicy.HasOverlappingSettings(["WakeOnLAN","WakeonLAN"])&&
    !ProfileApplyPolicy.HasOverlappingSettings(["BootUpNumLockStatus","OptionKeysDisplay"]),"batch alias groups recognize new independent names");
var localBatchFolder=Path.Combine(Path.GetTempPath(),"LBM-LocalBatch-"+Guid.NewGuid().ToString("N"));
try
{
    using var localBatchSession=new RemoteEditAuthFixture();
    var localBatchEngine=new LocalSettingBatch(new LocalBatchFixture(remoteBatchInventory,remoteBatchState.Rows),_=>localBatchSession);
    var localBatchReview=localBatchEngine.Review(remoteBatchInventory,remoteBatchChanges.Select(c=>c.Name));
    Check(LocalSettingBatch.Reason(localBatchReview,remoteBatchChanges,DateTimeOffset.UtcNow) is null,"local batch review uses exact independent choices");
    var localOutcome=localBatchEngine.Apply(localBatchReview,remoteBatchChanges,null,localBatchFolder);
    Check(localOutcome.SaveAcknowledged&&localOutcome.StagedCount==3&&localBatchSession.Calls.SequenceEqual(new[]{"stage","stage","stage","save"})&&
        localOutcome.BackupPath is string localIntent&&File.Exists(localIntent)&&File.Exists(localIntent+".result.json"),"local batch one Save and durable result");
    using var localBlockedSession=new RemoteEditAuthFixture();
    var localChangedEngine=new LocalSettingBatch(new LocalBatchFixture(remoteBatchInventory with{BiosVersion="Changed"},remoteBatchState.Rows),_=>localBlockedSession);
    Check(localChangedEngine.Apply(localBatchReview,remoteBatchChanges,null,localBatchFolder).Status=="Blocked"&&localBlockedSession.Calls.Count==0,
        "local batch blocks changed firmware before staging");
    using var localFailedSession=new RemoteEditAuthFixture{FailStage=2};
    var localFailedEngine=new LocalSettingBatch(new LocalBatchFixture(remoteBatchInventory,remoteBatchState.Rows),_=>localFailedSession);
    Check(localFailedEngine.Apply(localBatchReview,remoteBatchChanges,null,localBatchFolder) is {Status:"StageFailed",StagedCount:1,SaveAcknowledged:false}&&
        localFailedSession.Calls.SequenceEqual(new[]{"stage","stage"}),"local batch stops at rejected stage");
}
finally{if(Directory.Exists(localBatchFolder))Directory.Delete(localBatchFolder,true);}




var pilotInventory=valid with {Classes=[..valid.Classes,"Lenovo_BiosSetting","Lenovo_BiosPasswordSettings",
    "Lenovo_PrivateFixture"],ProductName="ThinkCentre Test",Settings=[valid.Settings[0],
    new("AssetTag","PrivateFixtureValue","AssetTag,PrivateFixtureValue")]};
PilotEvidenceReport ObservePilot(PilotFixture fixture)=>PilotEvidence.Collect(fixture,"0.1.0-preview.3",new Version(10,0,26100),"X64",false);
var pilotFixture=new PilotFixture(pilotInventory,choices);
var pilot=ObservePilot(pilotFixture);
Check(pilot.Status=="Observed"&&pilot.ExitCode==0&&pilot.Choices.Single().CurrentValueReported==true&&
    pilotFixture.Calls.SequenceEqual(new[]{"scan","WakeOnLAN"}),"pilot observation reads fixed choices without writes");
string pilotJson=System.Text.Json.JsonSerializer.Serialize(pilot,Codec.Json);
Check(!pilotJson.Contains("PrivateFixture")&&!pilotJson.Contains("AssetTag")&&!pilotJson.Contains("Disable")&&
    !pilotJson.Contains("Enable"),"pilot evidence excludes arbitrary setting values and classes");
pilotFixture=new PilotFixture(pilotInventory with{Warnings=["PrivateFixture warning"]},choices);
pilot=ObservePilot(pilotFixture);
Check(pilot.Status=="ReviewRequired"&&pilot.ExitCode==3&&pilot.WarningCount==1&&
    !System.Text.Json.JsonSerializer.Serialize(pilot).Contains("PrivateFixture"),"pilot warnings counted without raw text");
pilotFixture=new PilotFixture(pilotInventory with{Manufacturer="Other"},choices);
Check(ObservePilot(pilotFixture).Status=="NotLenovo"&&pilotFixture.Calls.SequenceEqual(new[]{"scan"}),"non-Lenovo does not query choices");
pilotFixture=new PilotFixture(pilotInventory with{Manufacturer="Unknown"},choices);
Check(ObservePilot(pilotFixture).IsLenovo is null&&pilotFixture.Calls.SequenceEqual(new[]{"scan"}),"unknown manufacturer is not confirmed non-Lenovo");
pilotFixture=new PilotFixture(pilotInventory with{Classes=["Lenovo_BiosSetting"]},choices);
Check(ObservePilot(pilotFixture).Choices.Single().Status=="NotTested"&&pilotFixture.Calls.SequenceEqual(new[]{"scan"}),"missing API stays not tested");
pilotFixture=new PilotFixture(pilotInventory with{Settings=[valid.Settings[0],valid.Settings[0] with{Name="wakeonlan"}]},choices);
Check(ObservePilot(pilotFixture).Choices.Single().Status=="Ambiguous"&&pilotFixture.Calls.SequenceEqual(new[]{"scan"}),"ambiguous names do not query choices");
pilotFixture=new PilotFixture(pilotInventory,choices){ThrowChoice=true};
pilot=ObservePilot(pilotFixture);
Check(pilot.Choices.Single().Status=="Unavailable"&&pilot.Status=="ReviewRequired"&&
    !System.Text.Json.JsonSerializer.Serialize(pilot).Contains("PrivateFixture"),"choice exceptions redacted");
pilotFixture=new PilotFixture(pilotInventory,choices){ThrowScan=true};
Check(ObservePilot(pilotFixture).Status=="Unavailable"&&pilotFixture.Calls.SequenceEqual(new[]{"scan"}),"scan failure explicitly unavailable");
Check(ObservePilot(new PilotFixture(pilotInventory,["Enable"])).Status=="ReviewRequired","current value missing from choices needs review");
Check(ObservePilot(new PilotFixture(pilotInventory,["Enable","Enable"])).Choices.Single().Status=="Unavailable","duplicate choices rejected");
Check(ObservePilot(new PilotFixture(pilotInventory with{PasswordState=null},choices)).Status=="ReviewRequired","unknown password state requires review");


var dashboardNow=DateTimeOffset.UtcNow;
var dashboardHardware=ObservePilot(new PilotFixture(pilotInventory,choices)) with{CapturedAt=dashboardNow};
var dashboardDomain=new DomainPilotReport(1,"0.1.0-preview.3",dashboardNow,"LocalSystem","Observed","Validated","MatchedRoster","AccountMatched","OwnFolderReadable");
byte[] PilotBytes<T>(T value)=>System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value,Codec.Json);
bool BadPilotBytes(byte[] data)
{
    try{_=PilotDashboard.Decode(data,"fixture.json",dashboardNow);return false;}
    catch(Exception ex) when(ex is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or FormatException){return true;}
}
Check(PilotDashboard.Decode(PilotBytes(dashboardHardware),"hardware.json",dashboardNow).Kind=="Hardware","dashboard decodes hardware observations");
var expandedEvidence=dashboardHardware with{
    SettingCount=10,
    Choices=new[]{"WakeOnLAN","WakeOnLANFromDock","WakeOnLANDock","AfterPowerLoss","After Power Loss",
        "RestoreACPowerLoss","ACPowerRecovery","BootUpNumLockStatus","OptionKeysDisplay"}
        .Select(name=>dashboardHardware.Choices[0] with{Setting=name}).ToArray()
};
Check(PilotDashboard.Decode(PilotBytes(expandedEvidence),"expanded.json",dashboardNow).Kind=="Hardware",
    "dashboard accepts the expanded documented pilot list");
Check(BadPilotBytes(PilotBytes(expandedEvidence with{Choices=[..expandedEvidence.Choices,
    dashboardHardware.Choices[0] with{Setting="SecureBoot"}]})),"dashboard still rejects unauthorized names");

Check(PilotDashboard.Decode(PilotBytes(dashboardDomain),"domain.json",dashboardNow).Kind=="Domain","dashboard decodes domain observations");
Check(BadPilotBytes(PilotBytes(dashboardHardware with{WarningCount=1})),"dashboard rejects contradictory observed hardware");
Check(BadPilotBytes(PilotBytes(dashboardHardware with{SchemaVersion=2})),"dashboard rejects unsupported schema");
Check(BadPilotBytes(PilotBytes(dashboardHardware with{CapturedAt=dashboardNow.AddHours(1)})),"dashboard rejects future capture");
Check(BadPilotBytes(PilotBytes(dashboardDomain with{IdentityContext="CurrentWindowsIdentity"})),"dashboard rejects user-mode SMB success");
Check(BadPilotBytes(PilotBytes(dashboardDomain with{Directory="AccountMismatch"})),"dashboard rejects contradictory domain result");
Check(BadPilotBytes(System.Text.Encoding.UTF8.GetBytes("{\"SchemaVersion\":1,\"SchemaVersion\":1}")),"dashboard rejects duplicate fields");
Check(BadPilotBytes(System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(PilotBytes(dashboardDomain)).Replace("\"NotVerified\"","\"Verified\""))),"dashboard rejects claimed server-side SMB verification");
string pilotDashFolder=Path.Combine(Path.GetTempPath(),"LBM-pilot-dashboard-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(pilotDashFolder);
try
{
    Check(PilotDashboard.Import(pilotDashFolder,dashboardNow).ExitCode==3,"empty pilot dashboard needs review");
    File.WriteAllBytes(Path.Combine(pilotDashFolder,"Hardware.json"),PilotBytes(dashboardHardware));
    File.WriteAllBytes(Path.Combine(pilotDashFolder,"Duplicate.json"),PilotBytes(dashboardHardware));
    File.WriteAllBytes(Path.Combine(pilotDashFolder,"Domain.json"),PilotBytes(dashboardDomain));
    var dash=PilotDashboard.Import(pilotDashFolder,dashboardNow);
    Check(dash.Reports.Length==2&&dash.Duplicates==1&&dash.HardwareReports==1&&dash.DomainReports==1&&
        dash.Models.Single().Reports==1&&dash.Observed==2&&dash.ExitCode==0&&dash.Acceptance=="ManualReviewRequired",
        "dashboard counts reports not machines and never approves stable");
    File.WriteAllBytes(Path.Combine(pilotDashFolder,"Review.json"),PilotBytes(dashboardHardware with{
        Status="ReviewRequired",WarningCount=1,ReviewReasons=["InventoryWarnings"]}));
    File.WriteAllText(Path.Combine(pilotDashFolder,"Bad.json"),"{");
    File.WriteAllBytes(Path.Combine(pilotDashFolder,"Large.json"),new byte[PilotDashboard.MaxBytes+1]);
    dash=PilotDashboard.Import(pilotDashFolder,dashboardNow);
    Check(dash.Reports.Length==3&&dash.Models.Single().Reports==2&&dash.Models.Single().NeedsReview==1&&
        dash.NeedsReview==1&&dash.Issues.Length==2&&dash.ExitCode==3,"dashboard preserves review observations and isolates malformed/oversized files");
    using var stopped=new CancellationTokenSource();stopped.Cancel();bool cancelled=false;
    try{_=PilotDashboard.Import(pilotDashFolder,dashboardNow,stopped.Token);}catch(OperationCanceledException){cancelled=true;}
    Check(cancelled,"dashboard import cancellation");
}
finally{Directory.Delete(pilotDashFolder,true);}


var acceptanceNow=DateTimeOffset.UtcNow;
string acceptanceZip=new string('A',64);
var emptyAcceptance=PilotAcceptance.Create("0.1.0-preview.4",acceptanceZip,acceptanceNow);
Check(emptyAcceptance.Items.Length==15&&emptyAcceptance.Items.All(i=>i.Outcome=="NotTested"),"acceptance template starts entirely untested");
bool RejectAcceptance(PilotAcceptanceManifest candidate,string version="0.1.0-preview.4",string? hash=null)
{
    try{PilotAcceptance.Validate(candidate,version,hash??acceptanceZip,acceptanceNow);return false;}
    catch(InvalidDataException){return true;}
}
Check(RejectAcceptance(emptyAcceptance,"0.1.0"),"preview evidence cannot be transferred to stable version");
Check(RejectAcceptance(emptyAcceptance,hash:new string('B',64)),"different tested ZIP rejected");
Check(RejectAcceptance(emptyAcceptance with{Items=emptyAcceptance.Items.Skip(1).ToArray()}),"missing acceptance case rejected");
Check(RejectAcceptance(emptyAcceptance with{Items=emptyAcceptance.Items.Select(i=>i with{Id="ThinkCentre"}).ToArray()}),"duplicate acceptance case rejected");
Check(RejectAcceptance(emptyAcceptance with{Items=emptyAcceptance.Items.Select(i=>i with{Outcome="Pass"}).ToArray()}),"bare pass rejected");
Check(RejectAcceptance(emptyAcceptance with{Items=emptyAcceptance.Items.Select(i=>i with{Outcome="Skipped"}).ToArray()}),"skip not allowed");
byte[] acceptanceEvidence=System.Text.Encoding.UTF8.GetBytes("Synthetic test only; no hardware acceptance.");
string acceptanceDigest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(acceptanceEvidence));
var fullAcceptance=emptyAcceptance with{Items=emptyAcceptance.Items.Select(i=>i with{
    Outcome="Pass",TestedUtc=acceptanceNow,Environment="Synthetic fixture",Notes="Synthetic fixture result",
    EvidenceSha256=[acceptanceDigest]}).ToArray()};
Check(!RejectAcceptance(fullAcceptance),"complete manual claim structure accepted");
Check(RejectAcceptance(fullAcceptance with{Items=fullAcceptance.Items.Select(i=>i with{TestedUtc=acceptanceNow.AddMinutes(1)}).ToArray()}),"future claimed test rejected");
Check(RejectAcceptance(fullAcceptance with{Items=fullAcceptance.Items.Select(i=>i with{EvidenceSha256=["../escape"]}).ToArray()}),"evidence traversal rejected");
Check(RejectAcceptance(fullAcceptance with{Items=fullAcceptance.Items.Select(i=>i with{EvidenceSha256=[acceptanceDigest,acceptanceDigest.ToLowerInvariant()]}).ToArray()}),"duplicate case evidence digest rejected");
string acceptanceRoot=Path.Combine(Path.GetTempPath(),"LBM-acceptance-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(acceptanceRoot);
try
{
    var templatePath=Path.Combine(acceptanceRoot,"Template.json");
    PilotAcceptance.SaveNew(templatePath,emptyAcceptance,acceptanceNow);
    var review=PilotAcceptance.Check(templatePath,emptyAcceptance.TestedVersion,acceptanceZip,acceptanceRoot,acceptanceNow);
    Check(review.Status=="Incomplete"&&review.NotTested==15&&review.ExitCode==3,"untested manifest remains incomplete");
    bool existingRejected=false;
    try{PilotAcceptance.SaveNew(templatePath,emptyAcceptance,acceptanceNow);}catch(IOException){existingRejected=true;}
    Check(existingRejected,"acceptance template never overwrites");
    var loadedAcceptance=PilotAcceptance.Load(templatePath,emptyAcceptance.TestedVersion,acceptanceZip,acceptanceNow);
    Check(loadedAcceptance.Manifest.Items.Length==15&&WimReadiness.IsSha256(loadedAcceptance.Sha256),"load template with exact digest");
    string originalEvidence=Path.Combine(acceptanceRoot,"Redacted.txt");
    File.WriteAllBytes(originalEvidence,acceptanceEvidence);
    string staged=PilotAcceptance.StageEvidence(originalEvidence,acceptanceRoot);
    Check(staged==acceptanceDigest&&File.ReadAllBytes(Path.Combine(acceptanceRoot,staged+".evidence")).SequenceEqual(acceptanceEvidence),
        "stage exact local evidence bytes by digest");
    Check(PilotAcceptance.StageEvidence(originalEvidence,acceptanceRoot)==staged,"identical evidence reused without replacement");
    string conflictPath=Path.Combine(acceptanceRoot,staged+".evidence");
    File.WriteAllText(conflictPath,"conflict");
    bool conflictRejected=false;
    try{_=PilotAcceptance.StageEvidence(originalEvidence,acceptanceRoot);}catch(InvalidDataException){conflictRejected=true;}
    Check(conflictRejected&&File.ReadAllText(conflictPath)=="conflict","staging refuses replacement of existing conflicting evidence");
    File.Delete(conflictPath);
    var completePath=Path.Combine(acceptanceRoot,"Complete.json");
    PilotAcceptance.SaveNew(completePath,fullAcceptance,acceptanceNow);
    review=PilotAcceptance.Check(completePath,fullAcceptance.TestedVersion,acceptanceZip,acceptanceRoot,acceptanceNow);
    Check(review.Status=="EvidenceIncomplete"&&review.EvidenceVerified==0,"all claimed pass but missing files remains incomplete");
    string evidencePath=Path.Combine(acceptanceRoot,acceptanceDigest+".evidence");
    File.WriteAllBytes(evidencePath,acceptanceEvidence);
    review=PilotAcceptance.Check(completePath,fullAcceptance.TestedVersion,acceptanceZip,acceptanceRoot,acceptanceNow);
    Check(review.Status=="ReadyForManualReview"&&review.EvidenceVerified==15&&review.ExitCode==0&&
        review.Acceptance=="ManualReviewRequired","matched bytes never auto-approve stable");
    File.WriteAllText(evidencePath,"changed");
    review=PilotAcceptance.Check(completePath,fullAcceptance.TestedVersion,acceptanceZip,acceptanceRoot,acceptanceNow);
    Check(review.Status=="EvidenceIncomplete","tampered evidence detected");
    File.WriteAllBytes(evidencePath,acceptanceEvidence);
    var failPath=Path.Combine(acceptanceRoot,"Fail.json");
    PilotAcceptance.SaveNew(failPath,fullAcceptance with{Items=fullAcceptance.Items.Select((i,n)=>n==0?i with{Outcome="Fail"}:i).ToArray()},acceptanceNow);
    review=PilotAcceptance.Check(failPath,fullAcceptance.TestedVersion,acceptanceZip,acceptanceRoot,acceptanceNow);
    Check(review.Status=="FailuresRecorded"&&review.Failed==1&&review.ExitCode==3,"manual failure blocks completeness");
    bool duplicateFields=false;
    try{_=PilotAcceptance.Decode(System.Text.Encoding.UTF8.GetBytes("{\"SchemaVersion\":1,\"SchemaVersion\":1}"),
        fullAcceptance.TestedVersion,acceptanceZip,acceptanceNow);}catch(InvalidDataException){duplicateFields=true;}
    Check(duplicateFields,"duplicate acceptance JSON fields rejected");
}
finally{Directory.Delete(acceptanceRoot,true);}

byte[] AppReleaseFixture(params object[] releases)=>System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(releases);
object AppRelease(string tag,bool prerelease=false,bool draft=false,object[]? assets=null)=>
    new{tag_name=tag,prerelease,draft,assets=assets??Array.Empty<object>()};
var appFixture=AppReleaseFixture(AppRelease("v1.1.0-preview.2",true),AppRelease("v1.0.0"),AppRelease("v9.0.0",draft:true));
Check(ApplicationUpdates.Review("0.1.0-preview.1","stable",appFixture).Release?.Version=="1.0.0","stable release selection");
Check(ApplicationUpdates.Review("0.1.0-preview.1","preview",appFixture).Release?.Version=="1.1.0-preview.2","preview channel");
Check(ApplicationUpdates.Review("2.0.0","preview",appFixture).Status=="NoNewerRelease","no downgrade");
Check(ApplicationUpdates.Review("1.0.0-preview.9","preview",AppReleaseFixture(AppRelease("v1.0.0",false),AppRelease("v1.0.0-rc.2",true))).Release?.Version=="1.0.0","stable sorts after rc");
Check(ApplicationUpdates.Review("1.0.0-preview.9","preview",AppReleaseFixture(AppRelease("v1.0.0-preview.10",true))).Release?.Version=="1.0.0-preview.10","numeric preview ordering");
Check(ApplicationUpdates.Review("0.1.0","stable",AppReleaseFixture()).Status=="NoNewerRelease","empty release list");
var appAsset=new{name="LenovoBIOSManager-1.0.0-win-x64.zip",browser_download_url="https://github.com/sgennadi/LenovoBIOSManager/releases/download/v1.0.0/LenovoBIOSManager-1.0.0-win-x64.zip",state="uploaded",size=12345,digest="sha256:"+new string('a',64)};
Check(ApplicationUpdates.Review("0.1.0","stable",AppReleaseFixture(AppRelease("v1.0.0",assets:[appAsset]))).Release?.PublishedSha256==new string('A',64),"published digest parsed");
bool BadAppRelease(byte[] data){try{_=ApplicationUpdates.Review("0.1.0","preview",data);return false;}catch(InvalidDataException){return true;}}
Check(BadAppRelease(AppReleaseFixture(AppRelease("v1.0.0",true))),"mismatched channel blocked");
Check(BadAppRelease(AppReleaseFixture(AppRelease("v1.0.0"),AppRelease("1.0.0"))),"ambiguous release version blocked");
Check(BadAppRelease(AppReleaseFixture(AppRelease("v1.0.0",assets:[new{name=appAsset.name,browser_download_url="https://example.invalid/update.zip",state="uploaded",size=12345}]))),"foreign asset rejected");
Check(BadAppRelease(AppReleaseFixture(AppRelease("v1.0.0",assets:[appAsset,appAsset]))),"duplicate asset rejected");
Check(ApplicationUpdates.Review("0.1.0","stable",AppReleaseFixture(AppRelease("v1.0.0"))).Release?.AssetName is null,"missing package explicitly represented");
Check(ApplicationUpdates.IsNewer("1.0.0","1.0.0-rc.2")&&!ApplicationUpdates.IsNewer("0.9.0","1.0.0"),"stage newer versions only");
string[] appPackageNames=["GUI/LenovoBIOSManager.exe","CLI/LenovoBIOSManager.Cli.exe","CLI/WinPE/LenovoBIOSManager.WinPE.exe","README.md","LICENSE"];
byte[] MakeAppZip(string[] names,bool link=false)
{
    using var output=new MemoryStream();
    using(var zip=new System.IO.Compression.ZipArchive(output,System.IO.Compression.ZipArchiveMode.Create,true))
        foreach(var name in names)
        {
            var e=zip.CreateEntry(name);if(link)e.ExternalAttributes=unchecked((int)0xA0000000);
            using var writer=new StreamWriter(e.Open());writer.Write("fixture");
        }
    return output.ToArray();
}
ApplicationPackageReport ReviewAppZip(byte[] bytes,string? pin=null,string? folder=null)
{
    using var stream=new MemoryStream(bytes);
    return ApplicationPackage.Inspect(stream,"1.0.0",pin??Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),folder);
}
bool BadAppZip(byte[] bytes,string? pin=null)
{try{_=ReviewAppZip(bytes,pin);return false;}catch(InvalidDataException){return true;}}
var appZipFixture=MakeAppZip(appPackageNames);

var appDownloadPin=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(appZipFixture));
var appDownloadRelease=new ApplicationRelease("v1.0.0","1.0.0",false,
    "https://github.com/sgennadi/LenovoBIOSManager/releases/tag/v1.0.0",
    appAsset.name,appAsset.browser_download_url,appZipFixture.Length,appDownloadPin);
var appCdn=new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/123/fixture.zip?signature=fixture");
HttpResponseMessage AppRedirect(Uri uri)
{
    var response=new HttpResponseMessage(System.Net.HttpStatusCode.Found);
    response.Headers.Location=uri;return response;
}
HttpResponseMessage AppBytes(byte[] bytes)=>new(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
Check(ApplicationAssetDownload.Source(appDownloadRelease,"0.9.0",appDownloadPin).MaxBytes==appZipFixture.Length,
    "release download requires exact reviewed asset identity and size");
Check(ApplicationAssetDownload.AllowedRedirect(appCdn)&&
    ApplicationAssetDownload.AllowedRedirect(new Uri("https://objects.githubusercontent.com/github-production-release-asset-2e65be/123/fixture?token=x"))&&
    !ApplicationAssetDownload.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com.example.invalid/github-production-release-asset/123/fixture"))&&
    !ApplicationAssetDownload.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com:8443/github-production-release-asset/123/fixture"))&&
    !ApplicationAssetDownload.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com/unrelated/123/fixture"))&&
    !ApplicationAssetDownload.AllowedRedirect(new Uri("http://release-assets.githubusercontent.com/github-production-release-asset/123/fixture"))&&
    !ApplicationAssetDownload.AllowedRedirect(new Uri("https://user@release-assets.githubusercontent.com/github-production-release-asset/123/fixture")),
    "release CDN redirects have narrow HTTPS host/path policy");
using(var handler=new AppHttpSequence([AppRedirect(appCdn),AppBytes(appZipFixture)]))
using(var client=new HttpClient(handler))
using(var output=new MemoryStream())
{
    var downloaded=await ApplicationAssetDownload.CopyAsync(client,appDownloadRelease,"0.9.0",appDownloadPin,output,null,null);
    Check(downloaded.Bytes==appZipFixture.Length&&output.ToArray().SequenceEqual(appZipFixture)&&handler.Requests.Count==2&&
        handler.Requests[0].AbsoluteUri==appDownloadRelease.AssetUrl&&handler.Requests[1]==appCdn,
        "bounded release redirect downloads exact pinned bytes without credentials");
}
async Task<bool> RejectAppAsset(ApplicationRelease release,string current,string pin,HttpResponseMessage[] responses,int requests)
{
    using var handler=new AppHttpSequence(responses);
    using var client=new HttpClient(handler);using var output=new MemoryStream();
    try{await ApplicationAssetDownload.CopyAsync(client,release,current,pin,output,null,null);return false;}
    catch(InvalidDataException){return handler.Requests.Count==requests;}
}
Check(await RejectAppAsset(appDownloadRelease,"0.9.0",new string('F',64),[],0),"published metadata conflicting with independent pin rejected before download");
Check(await RejectAppAsset(appDownloadRelease,"1.0.0",appDownloadPin,[],0),"automatic download cannot downgrade or reinstall current version");
Check(await RejectAppAsset(appDownloadRelease with{AssetUrl="https://example.invalid/archive.zip"},"0.9.0",appDownloadPin,[],0),
    "arbitrary release asset rejected before request");
Check(await RejectAppAsset(appDownloadRelease,"0.9.0",appDownloadPin,[AppRedirect(new Uri("https://example.invalid/package.zip"))],1),
    "foreign redirect never followed");
Check(await RejectAppAsset(appDownloadRelease,"0.9.0",appDownloadPin,[AppRedirect(appCdn),AppRedirect(appCdn)],2),
    "redirect loop rejected");
Check(await RejectAppAsset(appDownloadRelease,"0.9.0",appDownloadPin,[AppBytes([1,2,3])],1),
    "release download size mismatch rejected");
var appChangedBytes=appZipFixture.ToArray();appChangedBytes[0]^=1;
Check(await RejectAppAsset(appDownloadRelease,"0.9.0",appDownloadPin,[AppBytes(appChangedBytes)],1),
    "same-size release download hash mismatch rejected");
using(var handler=new AppHttpSequence([]))
using(var client=new HttpClient(handler))
using(var output=new MemoryStream())
using(var cancelled=new CancellationTokenSource())
{
    cancelled.Cancel();bool rejected=false;
    try{await ApplicationAssetDownload.CopyAsync(client,appDownloadRelease,"0.9.0",appDownloadPin,output,null,null,cancelled.Token);}
    catch(OperationCanceledException){rejected=true;}
    Check(rejected&&handler.Requests.Count==0,"pre-cancelled application download does not contact release endpoint");
}

Check(ReviewAppZip(appZipFixture).Files.Length==5,"fixed application archive");
Check(BadAppZip(appZipFixture,new string('A',64)),"wrong archive hash blocked");
Check(BadAppZip(MakeAppZip([..appPackageNames,"../evil.exe"])),"archive traversal blocked");
Check(BadAppZip(MakeAppZip([..appPackageNames,"GUI/lenovobiosmanager.exe"])),"case collision blocked");
Check(BadAppZip(MakeAppZip([..appPackageNames,appPackageNames[0]])),"duplicate entry blocked");
Check(BadAppZip(MakeAppZip(appPackageNames,true)),"symlink entries blocked");
Check(BadAppZip(MakeAppZip(appPackageNames[..4])),"missing package file blocked");
string appStageFixture=Path.Combine(Path.GetTempPath(),"LBM-app-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(appStageFixture);
try
{
    Check(ReviewAppZip(appZipFixture,folder:appStageFixture).Status=="StagedForReview"&&
        File.Exists(Path.Combine(appStageFixture,"GUI","LenovoBIOSManager.exe")),"archive stages to empty directory");
    bool appOverwrite=false;
    try{_=ReviewAppZip(appZipFixture,folder:appStageFixture);}catch(InvalidDataException){appOverwrite=true;}
    Check(appOverwrite,"existing extraction directory not overwritten");
    var expectedApp=ReviewAppZip(appZipFixture);
    ApplicationPackage.VerifyExtracted(appStageFixture,expectedApp);
    Check(true,"verified extracted version matches approved ZIP");
    string extraApp=Path.Combine(appStageFixture,"GUI","extra.dll");
    File.WriteAllText(extraApp,"fixture");
    bool extraRejected=false;try{ApplicationPackage.VerifyExtracted(appStageFixture,expectedApp);}catch(InvalidDataException){extraRejected=true;}
    Check(extraRejected,"extra installed DLL rejected");File.Delete(extraApp);
    string changedApp=Path.Combine(appStageFixture,"GUI","LenovoBIOSManager.exe");
    File.WriteAllText(changedApp,"changed");
    bool changedRejected=false;try{ApplicationPackage.VerifyExtracted(appStageFixture,expectedApp);}catch(InvalidDataException){changedRejected=true;}
    Check(changedRejected,"changed installed bytes rejected");
    File.Delete(changedApp);
    bool missingApp=false;try{ApplicationPackage.VerifyExtracted(appStageFixture,expectedApp);}catch(InvalidDataException){missingApp=true;}
    Check(missingApp,"missing installed executable rejected");
}
finally{Directory.Delete(appStageFixture,true);}


Check(Policy.Validate(valid,change,choices)==null,"valid pilot");
Check(Policy.Validate(valid with{Manufacturer="Other"},change,choices)!=null,"reject non-Lenovo");
Check(Policy.Validate(valid with{PasswordState=null},change,choices)!=null,"unknown password state");
Check(Policy.Validate(valid with{PasswordState=2},change,choices)!=null,"password-protected");
Check(Policy.Validate(valid with{PasswordState=128},change,choices)!=null,"certificate protection");
Check(Policy.Validate(valid with{Classes=[]},change,choices)!=null,"unsupported capability");
Check(Policy.Validate(valid,change with{Expected="Old"},choices)!=null,"stale preview");
Check(Policy.Validate(valid,change with{Desired="enable"},choices)!=null,"case-sensitive value");
Check(Policy.Validate(valid,change with{Desired="Disable"},choices)!=null,"no-op");
Check(Policy.Validate(valid,change with{Name="SecureBoot"},choices)!=null,"security setting blocked");
Check(Policy.Validate(valid,change with{Desired="Enable;"},["Enable;"])!=null,"reject delimiter");
Check(Policy.Validate(valid with{Settings=[valid.Settings[0],valid.Settings[0]]},change,choices)!=null,"duplicate name blocked");
var identical = ProfileComparison.Compare(valid,valid);
Check(identical.Compliant && identical.MatchingSettings==1,"identical snapshot comparison");
var changed = valid with { Settings = [new("WakeOnLAN","Enable","WakeOnLAN,Enable")] };
var different = ProfileComparison.Compare(valid,changed);
Check(!different.Compliant && different.Differences.Single().Kind==DifferenceKind.Changed,"changed setting");
var extra = valid with { Settings = [valid.Settings[0],new("Extra","X","Extra,X")] };
Check(ProfileComparison.Compare(valid,extra).Differences.Single().Kind==DifferenceKind.Extra,"extra setting");
Check(ProfileComparison.Compare(extra,valid).Differences.Single().Kind==DifferenceKind.Missing,"missing setting");
Check(ProfileComparison.Compare(valid,valid with { Model="Other model" }).Compliant==false,"cross-model not compliant");
Check(ProfileComparison.Compare(valid,valid with { BiosVersion="NEW" }).Compliant==false,"different firmware not compliant");
Check(ProfileComparison.Compare(valid,valid with { Warnings=["WMI warning"] }).Compliant==false,"partial scan not compliant");
Check(ProfileComparison.Compare(valid,valid with { Settings=[valid.Settings[0],valid.Settings[0]] }).Differences.Single().Kind==DifferenceKind.Ambiguous,"ambiguous snapshot");
var caseChanged = valid with { Settings = [new("wakeonlan","Disable","wakeonlan,Disable")] };
Check(ProfileComparison.Compare(valid,caseChanged).Differences.Length==2,"exact setting names only");
string snapshotFile = Path.Combine(Path.GetTempPath(),"LenovoBIOSManager-test-"+Guid.NewGuid()+".json");
try {
    Codec.WriteInventory(snapshotFile,valid);
    Check(ProfileComparison.Compare(valid,ProfileComparison.LoadSnapshot(snapshotFile)).Compliant,"snapshot round-trip");
} finally { if(File.Exists(snapshotFile))File.Delete(snapshotFile); }
Check(PasswordDecoder.Decode(3).ReportedProtection.Length==2,"POP and SVP mask");
Check(PasswordDecoder.Decode(66).ReportedProtection.Any(s=>s.Contains("SMP")),"system management flag");
Check(PasswordDecoder.Decode(128).ReportedProtection.Single()=="BIOS certificate flag","certificate flag");
Check(PasswordDecoder.Decode(130).Ambiguous,"mixed certificate/password mask");
Check(PasswordDecoder.Decode(256).UnknownBits==256,"unknown protection bits");
Check(PasswordDecoder.Decode(null).Ambiguous,"unavailable password mask");
Check(LegacyChoices.Read("WakeonLAN,Disabled;[Optional:Automatic,Disabled,Primary]").SequenceEqual(new[]{"Automatic","Disabled","Primary"}),"embedded legacy choices");
Check(LegacyChoices.Read("WakeonLAN,Disabled").Length==0,"do not guess choices");
Check(LegacyChoices.Read("WakeonLAN,Disabled;[Optional:A,B").Length==0,"malformed legacy section");
Check(LegacyChoices.Read("WakeonLAN,Disabled;[Optional:A,A]").Length==0,"duplicate legacy choices rejected");
Check(LegacyChoices.Read("WakeonLAN,Disabled;[Optional:A,B]extra").Length==0,"unknown trailing metadata rejected");
Check(BiosCapabilities.FamilyHint(valid with {ProductName="ThinkCentre M90q"})=="ThinkCentre","marketing name family hint");
Check(BiosCapabilities.FamilyHint(valid)=="Unknown","do not guess family from machine type");
Check(BiosCapabilities.Inspect(valid with {Classes=["Lenovo_BiosSetting"]}).Features.Any(f=>f.Feature=="Selection API"&&f.Detection=="Not detected"),"capability missing");
Check(Policy.Validate(valid with {Warnings=["partial scan"]},change,choices)!=null,"partial inventory blocks writes");
Check(!((valid with {Manufacturer="Not Lenovo"}).IsLenovo),"exact manufacturer match");
Check(EfiBootCodec.ParseOrder([1,0,0x34,0x12]).SequenceEqual(new ushort[]{1,0x1234}),"UEFI little-endian BootOrder");
Check(EfiBootCodec.ParseNumber([0x34,0x12])==0x1234,"BootNext identifier");
Check(EfiBootCodec.ParseFlag([1])&&!EfiBootCodec.ParseFlag([0]),"UEFI boolean");
void Reject(Action act,string label){bool rejected=false;try{act();}catch(InvalidDataException){rejected=true;}Check(rejected,label);}
Reject(()=>EfiBootCodec.ParseOrder([1]),"reject truncated BootOrder");
Reject(()=>EfiBootCodec.ParseOrder([1,0,1,0]),"reject duplicate BootOrder");
Reject(()=>EfiBootCodec.ParseNumber([0,0,0,0]),"reject invalid BootNext size");
Reject(()=>EfiBootCodec.ParseFlag([2]),"reject invalid Secure Boot flag");
byte[] BootSample(byte[] nodes,uint attr=1)
{
    byte[] name=System.Text.Encoding.Unicode.GetBytes("UEFI test\0");
    byte[] data=new byte[6+name.Length+nodes.Length+3];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(data,attr);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4),(ushort)nodes.Length);
    name.CopyTo(data,6);nodes.CopyTo(data,6+name.Length);
    return data;
}
byte[] ip=new byte[27];ip[0]=3;ip[1]=12;ip[2]=27;
byte[] endNode=[0x7f,0xff,4,0];
var option=EfiBootCodec.ParseOption(1,BootSample([..ip,..endNode]));
Check(option.Valid&&option.Active&&option.Id=="Boot0001"&&option.PathKinds.Contains("IPv4"),"IPv4 boot option");
var usb=EfiBootCodec.ParseOption(2,BootSample([3,5,6,0,0,0,..endNode],8));
Check(usb.Valid&&!usb.Active&&usb.Hidden&&usb.PathKinds.Contains("USB"),"USB hidden inactive option");
Check(!EfiBootCodec.ParseOption(1,BootSample([3,5,0,0,..endNode])).Valid,"reject zero-length path node");
Check(!EfiBootCodec.ParseOption(1,BootSample(ip)).Valid,"reject missing end node");
Check(!EfiBootCodec.ParseOption(1,[1,0,0,0,0,0,65,0]).Valid,"reject unterminated description");
Check(!EfiBootCodec.ParseOption(1,BootSample([])).Valid,"no path not verified");
var bootReport=new FirmwareBootInventory("UEFI","Read only",[1],1,null,true,false,
    [new FirmwareBootEntry(1,"Test PXE",1,["IPv4"],true,"test")],[]);
Check(BootNextPolicy.TryParseId("Boot00aB",out ushort parsedId)&&parsedId==0xAB,"parse exact BootNNNN identifier");
Check(!BootNextPolicy.TryParseId("Boot1",out _)&&!BootNextPolicy.TryParseId("Boot+001",out _),"reject invalid BootNext identifier");
Check(BootNextPolicy.ValidateSchedule(bootReport,1,VolumeProtection.Off,false)==null,"eligible one-time boot");
Check(BootNextPolicy.ValidateSchedule(bootReport with{BootNext=2},1,VolumeProtection.Off,false)!=null,"preserve preexisting BootNext");
Check(BootNextPolicy.ValidateSchedule(bootReport,2,VolumeProtection.Off,false)!=null,"reject target outside order");
Check(BootNextPolicy.ValidateSchedule(bootReport,1,VolumeProtection.Unknown,true)!=null,"unknown BitLocker blocked");
Check(BootNextPolicy.ValidateSchedule(bootReport,1,VolumeProtection.On,false)!=null,"protected BitLocker acknowledgment required");
Check(BootNextPolicy.ValidateSchedule(bootReport,1,VolumeProtection.On,true)==null,"explicit recovery readiness");
Check(BootNextPolicy.ValidateSchedule(bootReport with{SetupMode=true},1,VolumeProtection.Off,false)!=null,"setup mode blocked");
Check(BootNextPolicy.ValidateSchedule(bootReport with{Warnings=["incomplete"]},1,VolumeProtection.Off,false)!=null,"partial firmware inventory blocked");
Check(BootNextPolicy.ValidateSchedule(bootReport with{Entries=[bootReport.Entries[0] with{Attributes=9}]},1,VolumeProtection.Off,false)!=null,"hidden boot target blocked");
Check(BootNextPolicy.ValidateSchedule(bootReport with{Entries=[bootReport.Entries[0] with{Attributes=0}]},1,VolumeProtection.Off,false)!=null,"inactive boot target blocked");
Check(BootNextPolicy.ValidateSchedule(bootReport with{Entries=[bootReport.Entries[0] with{Attributes=0x101}]},1,VolumeProtection.Off,false)!=null,"nonboot application blocked");
Check(BootNextPolicy.ValidateCancel(1,7,1)==null,"explicit matching cancel");
Check(BootNextPolicy.ValidateCancel(2,7,1)!=null,"changed pending entry not cancelled");
Check(BootNextPolicy.ValidateCancel(1,0x27,1)!=null,"authenticated variable deletion blocked");
Check(BootNextPolicy.ValidateCancel(null,0,1)!=null,"no pending entry");
var winpeXml="<WIM><IMAGE INDEX=\"1\"><NAME>WinPE</NAME><WINDOWS><ARCH>9</ARCH><INSTALLATIONTYPE>WindowsPE</INSTALLATIONTYPE></WINDOWS></IMAGE></WIM>";
var winpeImages=WimMetadata.Parse(winpeXml);
var wimInfo=new WimReport(1,1,1,1,500000000,winpeImages,[]);
Check(wimInfo.Eligible,"x64 WinPE metadata and boot index");
Check(!(wimInfo with{BootIndex=0}).Eligible,"nonbootable install image rejected");
Check(!(wimInfo with{TotalParts=2}).Eligible,"split WIM rejected");
Check(!(wimInfo with{Images=[winpeImages[0] with{Architecture="12"}]}).Eligible,"ARM64 WIM blocked by x64 preview");
Check(!(wimInfo with{Images=[winpeImages[0] with{InstallationType="Client"}]}).Eligible,"non-WinPE rejected");
Check(!(wimInfo with{Warnings=["partial metadata"]}).Eligible,"incomplete WIM metadata");
Check(WimMetadata.IsSdiHeader("$SDI0001"u8)&&!WimMetadata.IsSdiHeader("Not SDI!"u8),"SDI header");
Reject(()=>WimMetadata.Parse("<WIM><IMAGE INDEX=\"1\"/><IMAGE INDEX=\"1\"/></WIM>"),"duplicate WIM indexes");
bool dtdRejected=false;try{WimMetadata.Parse("<!DOCTYPE WIM [<!ENTITY x SYSTEM 'file:///test'>]><WIM>&x;</WIM>");}catch(System.Xml.XmlException){dtdRejected=true;}
Check(dtdRejected,"WIM XML DTD rejected");
Guid testLoader=Guid.NewGuid(),testRam=Guid.NewGuid();
var plan=WimBcdPlan.Build(@"C:\WinPE\Offline.bcd",@"C:\WinPE\boot.wim",@"C:\WinPE\boot.sdi",testLoader,testRam);
Check(plan[0].SequenceEqual(new[]{"/createstore",@"C:\WinPE\Offline.bcd"})&&plan.Skip(1).All(a=>a[0]=="/store"&&a[1]==@"C:\WinPE\Offline.bcd"),"all BCD commands explicitly offline");
Check(plan.Any(a=>a.Contains(@"ramdisk=[C:]\WinPE\boot.wim,"+testRam.ToString("B"))),"unique RAM disk options");
Check(plan.Any(a=>a.Contains(@"\Windows\System32\winload.efi")),"UEFI WinPE loader");
bool invalidPath=false;try{WimBcdPlan.Build(@"C:\WinPE\Offline.bcd",@"C:\a,b\boot.wim",@"C:\WinPE\boot.sdi",testLoader,testRam);}catch(ArgumentException){invalidPath=true;}
Check(invalidPath,"reject BCD delimiter in path");
var readyManifest=new PreparedWimManifest(1,"OfflinePrepared",testLoader,testRam,
    "boot.wim","boot.sdi","Offline.bcd",new string('A',64),new string('b',64));
Check(WimReadiness.ValidManifest(readyManifest),"prepared manifest schema");
Check(!WimReadiness.ValidManifest(readyManifest with{Wim=@"..\other.wim"}),"manifest path substitution rejected");
Check(!WimReadiness.ValidManifest(readyManifest with{WimSha256="abc"}),"manifest hash format required");
Check(!WimReadiness.ValidManifest(readyManifest with{LoaderId=testRam}),"manifest IDs unique");
Check(WimReadiness.SuggestedRam(500000000,4096)==4UL*1024*1024*1024,"preview RAM floor");
Check(WimReadiness.SuggestedRam(4L*1024*1024*1024,4096)>6UL*1024*1024*1024,"larger image RAM heuristic");
var bcdState=new BcdBootState(true,testLoader,[testLoader],[],false,[]);
Check(WimReadiness.BcdBlockReason(bcdState)==null,"no pending BCD boot sequence");
Check(WimReadiness.BcdBlockReason(bcdState with{BootSequence=[testLoader]})!=null,"pending BCD sequence blocks");
Check(WimReadiness.BcdBlockReason(bcdState with{PersistBootSequence=true})!=null,"persistent BCD sequence blocks");
Check(WimReadiness.BcdBlockReason(bcdState with{Known=false})!=null,"unknown BCD state blocked");
Check(WimReadiness.BcdBlockReason(bcdState with{DisplayOrder=[]})!=null,"missing display order blocked");
Check(WimReadiness.FirmwareBlockReason(bootReport)==null,"firmware preflight");
Check(WimReadiness.FirmwareBlockReason(bootReport with{BootNext=1})!=null,"existing UEFI BootNext blocks WIM");
Check(new EncryptionReadiness(true,0,0,"test").FullyDecrypted,"decrypted volume");
Check(!new EncryptionReadiness(true,0,1,"test").FullyDecrypted,"suspended encryption not decrypted");
Check(!new EncryptionReadiness(false,null,null,"test").FullyDecrypted,"unknown encryption blocked");
Guid oneTimeId=Guid.NewGuid(),oneTimeRam=Guid.NewGuid();
var oneTimeCommands=WimBcdPlan.BuildOneTimeObjects(@"C:\WinPE\boot.wim",@"C:\WinPE\boot.sdi",oneTimeId,oneTimeRam);
Check(oneTimeCommands.Length==10&&oneTimeCommands.All(a=>a[0] is "/create" or "/set"),"live plan creates private objects only");
Check(oneTimeCommands.Any(a=>a.Contains(WimBcdPlan.OneTimeDescription(oneTimeId))),"unique application marker");
Check(OneTimeBcdPolicy.CanSchedule(bcdState,oneTimeId)==null,"new private loader eligible");
Check(OneTimeBcdPolicy.CanSchedule(bcdState,testLoader)!=null,"existing default cannot become temporary loader");
var pendingBcd=bcdState with {BootSequence=[oneTimeId]};
Check(OneTimeBcdPolicy.SamePermanentState(bcdState,pendingBcd),"one-time sequence does not change permanent state");
Check(!OneTimeBcdPolicy.SamePermanentState(bcdState,bcdState with{DisplayOrder=[oneTimeId]}),"permanent order mismatch");
Check(OneTimeBcdPolicy.CanCancel(pendingBcd,oneTimeId,true)==null,"matching private sequence can be cancelled");
Check(OneTimeBcdPolicy.CanCancel(pendingBcd,oneTimeId,false)!=null,"no cancellation without application marker");
Check(OneTimeBcdPolicy.CanCancel(pendingBcd with{BootSequence=[oneTimeId,testLoader]},oneTimeId,true)!=null,"multi-entry sequence preserved");
Check(OneTimeBcdPolicy.CanCancel(pendingBcd with{PersistBootSequence=true},oneTimeId,true)!=null,"persistent sequence not cancelled");
var appIdentity=new BcdEntryIdentity(oneTimeId,true,WimBcdPlan.OneTimeDescription(oneTimeId),
    @"\Windows\System32\winload.efi","test");
Check(appIdentity.ApplicationMarker,"exact typed BCD identity");
Check(!(appIdentity with{Description="Prefix "+appIdentity.Description}).ApplicationMarker,"substring marker not accepted");
Check(!(appIdentity with{Path=@"\Other\winload.efi"}).ApplicationMarker,"exact application path required");
Check(OneTimeBcdPolicy.Describe(bcdState,null).Status=="Idle","status idle");
Check(OneTimeBcdPolicy.Describe(pendingBcd,appIdentity).CanCancel,"recognize pending application entry");
Check(!OneTimeBcdPolicy.Describe(pendingBcd,appIdentity with{Known=false}).CanCancel,"unverified identity not cancellable");
Check(OneTimeBcdPolicy.Describe(pendingBcd with{PersistBootSequence=true},appIdentity).Status=="Persistent","persistent status");
Check(!OneTimeBcdPolicy.Describe(pendingBcd with{BootSequence=[oneTimeId,testLoader]},appIdentity).CanCancel,"multiple entries not cancellable");
Check(OneTimeBcdPolicy.Describe(bcdState with{Known=false},null).Status=="Unknown","unknown readback status");
Check(IsoMediaPolicy.OpticalDeviceName(@"\\.\CDROM12")=="CDROM12","native ISO device identity");
Check(IsoMediaPolicy.OpticalDeviceName(@"\\.\PhysicalDrive1")==null,"no nonoptical disk mapping");
Check(IsoMediaPolicy.OpticalDeviceName(@"\\.\CDROM12\extra")==null,"reject unexpected ISO device path");
Check(IsoMediaPolicy.OpticalDeviceName(@"\\.\CDROM4294967296")==null,"reject oversized optical number");
Check(IsoMediaPolicy.FindUniqueDrive(@"\Device\CdRom2",[(@"E:\",@"\Device\CdRom1"),(@"F:\",@"\Device\CdRom2")])==@"F:\","map exact optical device");
Check(IsoMediaPolicy.FindUniqueDrive(@"\Device\CdRom2",[(@"E:\",@"\Device\CdRom2"),(@"F:\",@"\Device\CdRom2")])==null,"ambiguous optical drive blocked");
Check(IsoMediaPolicy.FindUniqueDrive(@"\Device\CdRom2",[(@"E:\",@"\Device\CdRom1")])==null,"do not guess newly added drive");
byte[] payload="Network test"u8.ToArray();
string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
var source=MediaDownload.Source("https://example.invalid/boot.wim",digest,"WIM",1000,false);
bool RejectUrl(string url,string hash,bool allow)
{
    try{_=MediaDownload.Source(url,hash,"test",1000,allow);return false;}catch(ArgumentException){return true;}
}
Check(RejectUrl("http://example.invalid/boot.wim",digest,false),"HTTP opt-in");
Check(MediaDownload.Source("http://example.invalid/boot.wim",digest,"WIM",1000,true).Uri.Scheme=="http","explicit HTTP");
Check(RejectUrl("https://user:pass@example.invalid/boot.wim",digest,false),"no embedded credentials");
Check(RejectUrl("https://example.invalid/wim?key=x",digest,false),"no query tokens");
Check(RejectUrl("file:///C:/boot.wim",digest,true),"no file scheme");
Check(RejectUrl("https://example.invalid/wim","bad",false),"trusted hash required");
async Task<bool> RejectTransfer(HttpResponseMessage response,DownloadSource input)
{
    using var client=new HttpClient(new HttpFixture(response));
    using var output=new MemoryStream();
    try{await MediaDownload.CopyAsync(client,input,output,null,null,CancellationToken.None);return false;}
    catch(Exception ex) when(ex is IOException or HttpRequestException or InvalidDataException){return true;}
}
using(var client=new HttpClient(new HttpFixture(new(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(payload)})))
using(var output=new MemoryStream())
{
    var transferred=await MediaDownload.CopyAsync(client,source,output,null,null,CancellationToken.None);
    Check(transferred.Sha256==digest&&output.ToArray().SequenceEqual(payload),"verified transfer");
}
Check(await RejectTransfer(new(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(payload)},source with{Sha256=new string('0',64)}),"bad hash");
Check(await RejectTransfer(new(System.Net.HttpStatusCode.Redirect){Content=new ByteArrayContent(payload)},source),"redirect blocked");
Check(await RejectTransfer(new(System.Net.HttpStatusCode.PartialContent){Content=new ByteArrayContent(payload)},source),"partial blocked");
Check(await RejectTransfer(new(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(payload)},source with{MaxBytes=1}),"size cap");
var encoded=new ByteArrayContent(payload);encoded.Headers.ContentEncoding.Add("gzip");
Check(await RejectTransfer(new(System.Net.HttpStatusCode.OK){Content=encoded},source),"encoded response blocked");
var truncated=new ByteArrayContent(payload);truncated.Headers.ContentLength=payload.Length+1;
Check(await RejectTransfer(new(System.Net.HttpStatusCode.OK){Content=truncated},source),"truncated response");
var cleanupIntent=new BcdCleanupIntent(2,oneTimeId,oneTimeRam,@"C:\WinPE");
var cleanupObjects=new BcdGraphObject[]{
    new(testLoader,0x10200003,"Windows",@"\Windows\System32\winload.efi",[]),
    new(oneTimeId,0x10200003,WimBcdPlan.OneTimeDescription(oneTimeId),@"\Windows\System32\winload.efi",[oneTimeRam]),
    new(oneTimeRam,0x30000000,WimBcdPlan.OneTimeRamDescription(oneTimeRam),null,[])
};
var cleanupGraph=new BcdGraph(true,cleanupObjects,[]);
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph,testLoader).Status=="Eligible","private pair eligible");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent with{Schema=1},bcdState,cleanupGraph,testLoader).Status=="Blocked","old journal not deleted");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,pendingBcd,cleanupGraph,testLoader).Status=="Blocked","pending sequence blocks cleanup");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph,oneTimeId).Status=="Blocked","current loader preserved");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph,null).Status=="Blocked","unknown current preserved");
var sharedGraph=cleanupGraph with{Objects=[cleanupObjects[0] with{References=[oneTimeRam]},cleanupObjects[1],cleanupObjects[2]]};
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,sharedGraph,testLoader).Status=="Blocked","shared ramdisk preserved");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph with{Complete=false},testLoader).Status=="Blocked","incomplete graph preserved");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph with{Objects=[cleanupObjects[0],cleanupObjects[1]]},testLoader).Status=="Blocked","partial pair preserved");
Check(BcdCleanupPolicy.Evaluate(cleanupIntent,bcdState,cleanupGraph with{Objects=[cleanupObjects[0]]},testLoader).Status=="AlreadyAbsent","absent pair idempotent");
Check(BcdCleanupPolicy.SameGraphExcept(cleanupGraph,cleanupGraph with{Objects=[cleanupObjects[0]]},oneTimeId,oneTimeRam),"expected deletion only");
Check(!BcdCleanupPolicy.SameGraphExcept(cleanupGraph,sharedGraph),"unexpected references detected");
var passwordInventory=valid with{PasswordState=2,ProductName="ThinkCentre M90q",Classes=["Lenovo_WmiOpcodeInterface"]};
var opcode=PasswordRotation.Inspect(passwordInventory);
Check(opcode.Eligible&&opcode.Mode=="Opcode","modern supervisor capability");
Check(!PasswordRotation.Inspect(passwordInventory with{PasswordState=0}).Eligible,"initial password unsupported");
Check(!PasswordRotation.Inspect(passwordInventory with{PasswordState=130}).Eligible,"certificate excluded");
Check(!PasswordRotation.Inspect(passwordInventory with{PasswordState=6}).Eligible,"disk protection excluded");
Check(!PasswordRotation.Inspect(passwordInventory with{ProductName="Unknown"}).Eligible,"unknown family blocked");
Check(PasswordRotation.Validate(opcode,"OldTest1","NewTest1;")!=null,"opcode delimiter rejected");
Check(PasswordRotation.Validate(opcode,"OldTest1","")!=null,"clearing blocked");
Check(PasswordRotation.Validate(opcode,"OldTest1","OldTest1")!=null,"same password blocked");
var pwCalls=new List<string>();
var pwResult=PasswordRotation.Execute(opcode,"OldTest1","NewTest2",s=>{pwCalls.Add(s);return "Success";});
Check(pwResult.Status=="Acknowledged"&&pwCalls.Count==5&&pwCalls[0].StartsWith("WmiOpcodePasswordAdmin:")&&pwCalls[^1]=="WmiOpcodePasswordSetUpdate","desktop opcode sequence");
pwCalls.Clear();
var pad=PasswordRotation.Inspect(passwordInventory with{ProductName="ThinkPad T14"});
pwResult=PasswordRotation.Execute(pad,"OldTest1","NewTest2",s=>{pwCalls.Add(s);return "Success";});
Check(pwResult.Status=="Acknowledged"&&pwCalls.Count==4&&!pwCalls[0].Contains("Admin"),"ThinkPad skips desktop authentication step");
pwCalls.Clear();
var legacyPassword=PasswordRotation.Inspect(passwordInventory with{Classes=["Lenovo_SetBiosPassword"]});
pwResult=PasswordRotation.Execute(legacyPassword,"OldTest","NewTest",s=>{pwCalls.Add(s);return "Success";});
Check(pwResult.Status=="Acknowledged"&&pwCalls.SequenceEqual(new[]{"pap,OldTest,NewTest,ascii,us;"}),"legacy rotation");
pwCalls.Clear();
pwResult=PasswordRotation.Execute(opcode,"OldTest1","NewTest2",s=>{pwCalls.Add(s);return pwCalls.Count==2?"Access Denied NewTest2":"Success";});
Check(pwResult.Status=="UnknownWriteState"&&pwCalls.Count==2&&!pwResult.Message.Contains("NewTest2"),"stop on failure and redact provider response");
pwResult=PasswordRotation.Execute(opcode,"OldTest1","NewTest2",_=>throw new IOException("OldTest1"));
Check(pwResult.Status=="UnknownWriteState"&&!pwResult.Message.Contains("OldTest1"),"redact provider exception");
var smart=SmartProfiles.Capture(valid,"Classroom",["WakeOnLAN"]);
Check(smart.Settings.Length==1&&smart.Settings[0].Desired=="Disable","focused profile capture");
Check(SmartProfiles.CaptureCandidates(valid).SequenceEqual(valid.Settings),"capture candidates include exact eligible rows");
var captureCollision=valid with{Settings=[valid.Settings[0],new("wakeonlan","Disable","wakeonlan,Disable")]};
Check(SmartProfiles.CaptureCandidates(captureCollision).Length==0,"capture candidates exclude case collision");
Check(SmartProfiles.CaptureCandidates(valid with{Warnings=["Fixture warning"]}).Length==0,"capture candidates require complete inventory");
bool collisionRejected=false;try{SmartProfiles.Capture(captureCollision,"Collision",["WakeOnLAN"]);}catch(InvalidDataException){collisionRejected=true;}
Check(collisionRejected,"direct profile capture rejects case collision");
Check(SmartProfiles.Plan(smart,captureCollision,_=>throw new Exception("Unexpected WMI query")).Rows.Single().Status=="Ambiguous","matching value cannot bypass ambiguous profile identity");
var profileReadCount=0;
var smartPlan=SmartProfiles.Plan(smart,valid,_=>{profileReadCount++;return choices;});
Check(smartPlan.AllMatched&&profileReadCount==0,"matched profile avoids unnecessary WMI choice query");
var wanted=smart with{Settings=[new("WakeOnLAN","Enable")]};
smartPlan=SmartProfiles.Plan(wanted,valid,_=>choices);
Check(smartPlan.Rows.Single().Status=="PilotCandidate","exact candidate");
Check(SmartProfiles.Plan(wanted,valid,_=>["Disable"]).Rows.Single().Status=="UnsupportedValue","unsupported value blocked");
Check(SmartProfiles.Plan(wanted,valid with{BiosVersion="Other"},_=>choices).Rows.Single().Status=="ReviewModel","cross firmware requires review");
Check(SmartProfiles.Plan(wanted,valid with{PasswordState=2},_=>choices).Rows.Single().Status=="Blocked","protected firmware blocked");
Check(SmartProfiles.Plan(wanted,valid with{Settings=[new("WakeonLAN","Disable","WakeonLAN,Disable")]},_=>choices).Rows.Single().Status=="Missing","no guessed aliases");
Check(SmartProfiles.Plan(wanted,valid with{Settings=[valid.Settings[0],valid.Settings[0]]},_=>choices).Rows.Single().Status=="Ambiguous","duplicate target setting");
Check(SmartProfiles.Plan(wanted,valid,_=>throw new IOException()).Rows.Single().Status=="Unavailable","selection query failure");
bool smartRejected=false;try{SmartProfiles.Validate(smart with{Settings=[new("SecureBoot","Disable")]});}catch(InvalidDataException){smartRejected=true;}
Check(smartRejected,"profile cannot request non-pilot security settings");
smartRejected=false;try{SmartProfiles.Validate(smart with{Settings=[new("WakeOnLAN","Enable"),new("WakeonLAN","Disable")]});}catch(InvalidDataException){smartRejected=true;}
Check(smartRejected,"profile rejects case-colliding names");
string profileTemp=Path.Combine(Path.GetTempPath(),"lbm-profile-"+Guid.NewGuid()+".json");
try{SmartProfiles.Save(profileTemp,smart);Check(SmartProfiles.Load(profileTemp).Settings.SequenceEqual(smart.Settings),"profile round trip");}
finally{if(File.Exists(profileTemp))File.Delete(profileTemp);}
var batchInventory=valid with {Settings=[valid.Settings[0],new("AfterPowerLoss","Disable","AfterPowerLoss,Disable")]};
var batchProfile=SmartProfiles.Capture(batchInventory,"Batch",["WakeOnLAN","AfterPowerLoss"]) with
    {Settings=[new("WakeOnLAN","Enable"),new("AfterPowerLoss","Enable")]};
var batchPlan=SmartProfiles.Plan(batchProfile,batchInventory,_=>choices);
Check(ProfileApplyPolicy.BlockReason(batchProfile,batchPlan)==null,"complete batch plan eligible");
Check(ProfileApplyPolicy.BlockReason(batchProfile,batchPlan with{SameModelAndBios=false})!=null,"batch model mismatch blocked");
Check(ProfileApplyPolicy.BlockReason(batchProfile,batchPlan with{Rows=[batchPlan.Rows[0]]})!=null,"incomplete batch blocked");
Check(ProfileApplyPolicy.BlockReason(batchProfile,batchPlan with{Rows=[batchPlan.Rows[0],batchPlan.Rows[1] with{Status="UnsupportedValue"}]})!=null,"unsupported batch row blocks whole profile");
var aliasInventory=valid with{Settings=[new("AfterPowerLoss","Disable","AfterPowerLoss,Disable"),new("ACPowerRecovery","Disable","ACPowerRecovery,Disable")]};
var aliasProfile=SmartProfiles.Capture(aliasInventory,"Aliases",["AfterPowerLoss","ACPowerRecovery"]);
Check(ProfileApplyPolicy.BlockReason(aliasProfile,SmartProfiles.Plan(aliasProfile,aliasInventory,_=>choices))!=null,"overlapping alias group blocked");
var authSettingInventory=valid with{PasswordState=2,ProductName="ThinkCentre test",
    Classes=[..valid.Classes,"Lenovo_WmiOpcodeInterface","Lenovo_SetBiosPassword"]};
var authSettingCapability=AuthenticatedSettings.Inspect(authSettingInventory);
Check(authSettingCapability.Eligible&&authSettingCapability.Mode=="Opcode","SVP settings choose Opcode");
Check(AuthenticatedSettings.Validate(authSettingInventory,change,choices)==null,"authenticated pilot eligibility");
Check(Policy.Validate(authSettingInventory,change,choices)!=null,"ordinary policy remains password-free");
Check(!AuthenticatedSettings.Inspect(authSettingInventory with{PasswordState=130}).Eligible,"certificate authentication excluded");
Check(!AuthenticatedSettings.Inspect(authSettingInventory with{PasswordState=0}).Eligible,"no SVP not eligible for authenticated path");
Check(!AuthenticatedSettings.SafePassword(authSettingCapability,"Test;1"),"reject password delimiter");
Check(AuthenticatedSettings.Validate(authSettingInventory,change,["Disable"])!=null,"authenticated selection rejected");
using(var authFake=new AuthSettingFixture())
{
    var authResult=AuthenticatedSettings.Execute(authSettingCapability,change,"TestOnly1",authFake,"fixture.json");
    Check(authResult.Status=="SavedPendingReboot"&&authFake.Calls.SequenceEqual(new[]{"stage:WakeOnLAN,Enable","auth:WmiOpcodePasswordAdmin:TestOnly1;","save:"}),"Opcode stage authenticate save");
}
var authLegacy=AuthenticatedSettings.Inspect(authSettingInventory with{Classes=[..valid.Classes,"Lenovo_SetBiosPassword"]});
using(var authFake=new AuthSettingFixture())
{
    var authResult=AuthenticatedSettings.Execute(authLegacy,change,"TestOnly1",authFake,"fixture.json");
    Check(authResult.Status=="SavedPendingReboot"&&authFake.Calls.SequenceEqual(new[]{"stage:WakeOnLAN,Enable,TestOnly1,ascii,us","save:TestOnly1,ascii,us"}),"legacy stage and save");
}
using(var authFake=new AuthSettingFixture{FailStep=2})
{
    var authResult=AuthenticatedSettings.Execute(authSettingCapability,change,"TestOnly1",authFake,"fixture.json");
    Check(authResult.Status=="AuthenticationFailed"&&authFake.Calls.Count==2&&!authResult.Message.Contains("TestOnly1"),"auth failure stops without Save or credential echo");
}
using(var authFake=new AuthSettingFixture{ThrowStep=1})
{
    var authResult=AuthenticatedSettings.Execute(authSettingCapability,change,"TestOnly1",authFake,"fixture.json");
    Check(authResult.Status=="UnknownWriteState"&&!authResult.Message.Contains("TestOnly1")&&authFake.Calls.Count==1,"credential-bearing exception redacted");
}
var protectedBatchInventory=batchInventory with{PasswordState=2,ProductName="ThinkCentre test",
    Classes=[..valid.Classes,"Lenovo_WmiOpcodeInterface","Lenovo_SetBiosPassword"]};
var protectedBatchPlan=SmartProfiles.Plan(batchProfile,protectedBatchInventory,_=>choices,true);
Check(protectedBatchPlan.AuthorizationMode=="ExistingSVP"&&protectedBatchPlan.Rows.All(r=>r.Status=="PilotCandidate"),
    "protected profile explicit SVP preview");
Check(SmartProfiles.Plan(batchProfile,protectedBatchInventory,_=>choices).Rows.All(r=>r.Status=="Blocked"),
    "ordinary plan never authorizes protected firmware");
Check(!ProfileApplyPolicy.SamePlan(protectedBatchPlan,protectedBatchPlan with{AuthorizationMode="PasswordFree"}),
    "authorization mode is part of plan identity");
Check(ProfileApplyPolicy.BlockReason(batchProfile,protectedBatchPlan with{AuthorizationMode="Unknown"})!=null,
    "invalid authorization mode blocked");
Check(SmartProfiles.Plan(batchProfile,protectedBatchInventory with{PasswordState=130},_=>choices,true)
    .Rows.All(r=>r.Status=="Blocked"),"certificate profile blocked");
Check(FirmwareCatalog.MachineType("12AB0001US")=="12AB","Lenovo machine type");
Check(FirmwareCatalog.MachineType("ThinkCentre")==null,"reject marketing model for catalog");
Check(FirmwareCatalog.CatalogUri("12AB","11").AbsoluteUri=="https://download.lenovo.com/catalog/12AB_win11.xml","Lenovo catalog address");
Check(!FirmwareCatalog.OfficialFile(new Uri("https://download.lenovo.com.evil.invalid/a.exe"),".exe"),"reject lookalike host");
Check(!FirmwareCatalog.OfficialFile(new Uri("http://download.lenovo.com/a.exe"),".exe"),"reject insecure firmware URL");
Check(!FirmwareCatalog.OfficialFile(new Uri("https://download.lenovo.com/a.exe?x=1"),".exe"),"reject firmware query token");
using(var catalogFixture=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
    "<packages><package><category>BIOS UEFI</category><location>https://download.lenovo.com/pccbbs/test/m3akt20a.xml</location></package><package><category>Audio</category><location>audio.xml</location></package></packages>")))
{
    Check(FirmwareCatalog.ReadCatalog(catalogFixture,FirmwareCatalog.CatalogUri("12AB","11")).Single().AbsolutePath.EndsWith("m3akt20a.xml"),"select BIOS descriptor only");
}
using(var descriptorFixture=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
    "<Package id='m3akt20a' version='M3AKT20A'><ReleaseDate>2026-01-01</ReleaseDate><Files><Installer><File><Name>m3akt20a.exe</Name></File></Installer><Readme><File><Name>m3akt20a.txt</Name></File></Readme></Files></Package>")))
{
    var candidate=FirmwareCatalog.ReadDescriptor(descriptorFixture,new Uri("https://download.lenovo.com/pccbbs/test/m3akt20a.xml"),"M3AKT19A");
    Check(candidate.InstallerUrl=="https://download.lenovo.com/pccbbs/test/m3akt20a.exe"&&candidate.Comparison=="Higher revision (review)","descriptor candidate is review only");
}
Check(FirmwareCatalog.Compare("M3AKT19A","M4AKT20A")=="Different image family","cross-family version never upgraded");
Check(FirmwareCatalog.Compare("N3XET19W","N3XET20W")=="Review version","ThinkPad version review");
Check(FirmwareCatalog.Compare("1.10","1.11")=="Review version","unknown version review");
bool catalogDtd=false;
try{using var fixture=new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE packages SYSTEM 'file:///test'><packages/>"));FirmwareCatalog.ReadCatalog(fixture,FirmwareCatalog.CatalogUri("12AB","11"));}
catch(System.Xml.XmlException){catalogDtd=true;}
Check(catalogDtd,"catalog external entities blocked");
var firmwareFixture=new FirmwareCandidate("test-bios","M3AKT20A","2026-01-01",
    "https://download.lenovo.com/pccbbs/test/test.xml","https://download.lenovo.com/pccbbs/test/test.exe",null,"Higher revision (review)");
var firmwareReport=new FirmwareCatalogReport("ReviewCandidates","12AB","11","M3AKT19A",
    FirmwareCatalog.CatalogUri("12AB","11").AbsoluteUri,[firmwareFixture],[]);
bool FirmwareRejected(Action act)
{
    try{act();return false;}catch(Exception ex)when(ex is ArgumentException or InvalidDataException){return true;}
}
Check(FirmwareDownloadPolicy.Select(firmwareReport,"test-bios")==firmwareFixture,"select exact official firmware");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Select(firmwareReport,"other")),"missing firmware ID rejected");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Select(firmwareReport with{Candidates=[firmwareFixture,firmwareFixture]},"test-bios")),"ambiguous package ID rejected");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Select(firmwareReport with{Status="Partial",Warnings=["missing descriptor"]},"test-bios")),"partial catalog blocked");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Select(firmwareReport with{CatalogUrl="https://example.invalid/catalog.xml"},"test-bios")),"unexpected catalog URL blocked");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Source(firmwareFixture with{InstallerUrl="https://example.invalid/test.exe"},new string('A',64))),"unofficial firmware download rejected");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.Source(firmwareFixture,"missing")),"firmware trusted pin required");
Check(FirmwareDownloadPolicy.Source(firmwareFixture,new string('A',64)).MaxBytes==2L*1024*1024*1024,"firmware package size limit");
Check(!FirmwareDownloadPolicy.SameCandidate(firmwareFixture,firmwareFixture with{Version="changed"}),"catalog change requires fresh preview");
Check(FirmwareReadiness.Power(true,1,128,255).Status=="Observed","desktop AC observed");
Check(FirmwareReadiness.Power(true,0,1,100).Status=="Blocked","AC disconnected");
Check(FirmwareReadiness.Power(true,255,128,255).Status=="Blocked","unknown AC");
Check(FirmwareReadiness.Power(true,1,255,100).Status=="Blocked","unknown battery");
Check(FirmwareReadiness.IsThinkPad("ThinkPad T14","ThinkPad"),"ThinkPad identity");
Check(FirmwareReadiness.IsThinkPad("ThinkPad X1 Yoga","ThinkPad"),"ThinkPad Yoga identity");
Check(!FirmwareReadiness.IsThinkPad("ThinkCentre M90q","ThinkCentre"),"desktop identity");
Check(!FirmwareReadiness.IsThinkPad("ThinkPad","ThinkCentre"),"ambiguous family");
Check(FirmwareReadiness.Power(true,1,8,24,true).Status=="Blocked","ThinkPad below 25 percent");
Check(FirmwareReadiness.Power(true,1,8,25,true).Status=="Observed","ThinkPad 25 percent boundary");
Check(FirmwareReadiness.Power(true,1,8,49,true).Status=="Observed","previous 50 percent heuristic removed");
Check(FirmwareReadiness.Power(true,1,8,75).Status=="Review","unknown battery model requires package review");
Check(FirmwareReadiness.Power(true,0,1,100,true).Status=="Blocked","ThinkPad AC required");
Check(FirmwareReadiness.Power(true,1,4,99).Status=="Blocked","critical flag overrides percent");
Check(FirmwareReadiness.Encryption(new(true,0,0,"fixture")).Status=="Observed","conversion zero protection off");
Check(FirmwareReadiness.Encryption(new(true,1,1,"fixture")).Status=="Review","active BitLocker needs review");
Check(FirmwareReadiness.Encryption(new(true,0,1,"fixture")).Status=="Review","protection off not equivalent to decrypted");
Check(FirmwareReadiness.Encryption(new(true,0,2,"fixture")).Status=="Blocked","encryption in progress");
Check(FirmwareReadiness.Encryption(new(false,null,null,"fixture")).Status=="Blocked","unknown encryption blocks");
Check(FirmwareReadiness.Reboot(true,["CBS"]).Status=="Blocked","pending reboot indicator");
Check(FirmwareReadiness.Reboot(false,[]).Status=="Blocked","unknown reboot diagnostic");
Check(new FirmwareReadinessReport(DateTimeOffset.UtcNow,[new("Vendor","Review","fixture")]).Status=="ReviewRequired","diagnostics never authorize flash");
var installDiagnostics=new FirmwareReadinessReport(DateTimeOffset.UtcNow,
    new[]{"Hardware","Power","BitLocker","Pending restart","UEFI","Windows boot manager"}
    .Select(n=>new FirmwareDiagnostic(n,"Observed","fixture")).Append(new("Vendor prerequisites","Review","fixture")).ToArray());
Check(FirmwareDownloadPolicy.PackageName(firmwareFixture)=="test.exe","retain original Lenovo package filename");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics).Status=="CandidateForReview","verified client preliminary readiness");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics).ExitCode==0,"candidate for review exit code");
Check(FirmwareClientReadiness.Evaluate("Missing","Higher revision (review)",installDiagnostics).ExitCode==2,"missing local package blocks readiness");
Check(FirmwareClientReadiness.Evaluate("ReusedForReview","Higher revision (review)",installDiagnostics).ExitCode==2,"requires explicit current local inspection");
Check(FirmwareClientReadiness.Evaluate("Rejected","Higher revision (review)",installDiagnostics).Status=="Blocked","rejected package blocks readiness");
Check(FirmwareClientReadiness.Evaluate("Cancelled",null,null).ExitCode==130,"cancelled inspection");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",null).ExitCode==2,"missing diagnostics blocked");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics with{
    Checks=installDiagnostics.Checks.Where(c=>c.Name!="Power").ToArray()}).Status=="Blocked","missing required check blocked");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics with{
    Checks=installDiagnostics.Checks.Select(c=>c.Name=="Power"?c with{Name="Hardware"}:c).ToArray()}).Status=="Blocked","duplicate diagnostic blocked");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics with{
    Checks=installDiagnostics.Checks.Select(c=>c.Name=="Power"?c with{Status="Blocked"}:c).ToArray()}).Status=="Blocked","power failure blocked");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics with{
    Checks=installDiagnostics.Checks.Select(c=>c.Name=="BitLocker"?c with{Status="Review"}:c).ToArray()}).Status=="ManualReview","encryption review is not ready");
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Higher revision (review)",installDiagnostics with{
    Checks=installDiagnostics.Checks.Select(c=>c.Name=="Pending restart"?c with{Status="Unexpected"}:c).ToArray()}).Status=="Blocked","unknown check status blocked");
foreach(string noHigher in new[]{"Same image code","Lower revision (review)","Different image family"})
    Check(FirmwareClientReadiness.Evaluate("VerifiedForReview",noHigher,installDiagnostics).Status=="NotCandidate","not candidate: "+noHigher);
Check(FirmwareClientReadiness.Evaluate("VerifiedForReview","Review version",installDiagnostics).Status=="ManualReview","unknown version ordering needs manual review");

var cachePackagePin=new string('A',64);
var cacheSignerPin=new string('B',64);
var cacheEntry=FirmwareCachePolicy.Create(firmwareReport,"test-bios",cachePackagePin,cacheSignerPin);
Check(cacheEntry.Schema==1&&cacheEntry.Sha256==cachePackagePin&&cacheEntry.Candidate.Comparison=="","cache canonical package identity");
Check(FirmwareCachePolicy.Matches(cacheEntry,FirmwareCachePolicy.Create(firmwareReport with{
    Candidates=[firmwareFixture with{Comparison="Same image code"}]},"test-bios",cachePackagePin.ToLowerInvariant(),cacheSignerPin)),
    "cache identity independent of device comparison and pin case");
Check(!FirmwareCachePolicy.Matches(cacheEntry,cacheEntry with{Schema=2}),"reject unknown cache schema");
Check(FirmwareCachePolicy.SamePackage(firmwareFixture,firmwareFixture with{Comparison="Review version"}),"preview ignores only device comparison");
Check(!FirmwareCachePolicy.SamePackage(firmwareFixture,firmwareFixture with{Version="changed"}),"stale package version blocks cache");
Check(!FirmwareCachePolicy.SamePackage(firmwareFixture,firmwareFixture with{ReadmeUrl="https://download.lenovo.com/changed.txt"}),"stale readme metadata blocks cache");
Check(!FirmwareCachePolicy.SamePackage(firmwareFixture,firmwareFixture with{Id="other"}),"stale package ID blocks cache");
Check(!FirmwareCachePolicy.Matches(cacheEntry,cacheEntry with{Candidate=cacheEntry.Candidate with{Version="changed"}}),"changed catalog metadata rejected");
Check(!FirmwareCachePolicy.Matches(cacheEntry,cacheEntry with{Candidate=cacheEntry.Candidate with{InstallerUrl="https://download.lenovo.com/other.exe"}}),"changed source rejected");
Check(!FirmwareCachePolicy.Matches(cacheEntry,cacheEntry with{CertificateSha256=new string('C',64)}),"changed signer pin rejected");
Check(!FirmwareCachePolicy.Matches(null,cacheEntry),"missing cache metadata rejected");
Check(FirmwareSharePolicy.ShareRoot(@"\\SERVER.example.org\LenovoBIOS")==@"\\server.example.org\LenovoBIOS","explicit ordinary FQDN share");
Check(FirmwareSharePolicy.PackagePath(@"\\server.example.org\LenovoBIOS",cacheEntry)==
    @"\\server.example.org\LenovoBIOS\"+cachePackagePin+@"\test.exe","derive shared package path from approved metadata");
foreach(var invalidShare in new[]{@"C:\Cache",@"\\server\BIOS",@"\\192.0.2.1\BIOS",@"\\server.example.org\C$",
    @"\\server.example.org\BIOS\extra",@"\\?\UNC\server.example.org\BIOS",@"\\server.example.org\..",
    @"\\server.example.org\BIOS\",@"\\server.example.org\NUL"})
    Check(FirmwareRejected(()=>FirmwareSharePolicy.ShareRoot(invalidShare)),"reject unsafe share "+invalidShare);
byte[] sharedFixture=[1,2,3,4,5];
string sharedPin=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(sharedFixture));
using(var sharedInput=new MemoryStream(sharedFixture))
using(var sharedOutput=new MemoryStream())
{
    var sharedCopy=await FirmwareSharePolicy.CopyAsync(sharedInput,sharedOutput,sharedFixture.Length,sharedPin,null,CancellationToken.None);
    Check(sharedCopy.Sha256==sharedPin&&sharedCopy.Bytes==sharedFixture.Length&&sharedOutput.ToArray().SequenceEqual(sharedFixture),"verified shared copy");
}
async Task<bool> SharedCopyRejected(long size,string pin,CancellationToken cancellation)
{
    try
    {
        using var input=new MemoryStream(sharedFixture);using var output=new MemoryStream();
        await FirmwareSharePolicy.CopyAsync(input,output,size,pin,null,cancellation);
        return false;
    }
    catch(Exception ex) when(ex is IOException or InvalidDataException or OperationCanceledException){return true;}
}
Check(await SharedCopyRejected(6,sharedPin,CancellationToken.None),"reject truncated share copy");
Check(await SharedCopyRejected(4,sharedPin,CancellationToken.None),"reject growing share copy");
Check(await SharedCopyRejected(5,new string('C',64),CancellationToken.None),"reject wrong shared bytes");
Check(await SharedCopyRejected(FirmwareDownloadPolicy.MaxPackageBytes+1,sharedPin,CancellationToken.None),"reject oversized shared package");
using(var cancelledShare=new CancellationTokenSource())
{
    cancelledShare.Cancel();
    Check(await SharedCopyRejected(5,sharedPin,cancelledShare.Token),"cancel shared copy");
}

Check(FirmwareCachePolicy.SignatureMatches(cacheEntry,"TrustedSignature",cachePackagePin,true,cacheSignerPin),"cache requires trusted pinned signature");
Check(!FirmwareCachePolicy.SignatureMatches(cacheEntry,"TrustedSignature",cachePackagePin,true,new string('C',64)),"other trusted signer rejected");
Check(!FirmwareCachePolicy.SignatureMatches(cacheEntry,"TrustedSignature",cachePackagePin,false,cacheSignerPin),"changed package hash rejected");
Check(!FirmwareCachePolicy.SignatureMatches(cacheEntry,"NotTrusted",cachePackagePin,true,cacheSignerPin),"current trust failure rejected");
Check(FirmwareRejected(()=>FirmwareCachePolicy.Create(firmwareReport,"test-bios",cachePackagePin,"missing")),"independent certificate pin required");
Check(FirmwareRejected(()=>FirmwareCachePolicy.Create(firmwareReport with{Status="Partial"},"test-bios",cachePackagePin,cacheSignerPin)),"partial target catalog blocks cache reuse");

Check(FirmwareRejected(()=>FirmwareDownloadPolicy.PackageName(firmwareFixture with{InstallerUrl="https://download.lenovo.com/CON.exe"})),"reserved package filename blocked");
Check(FirmwareRejected(()=>FirmwareDownloadPolicy.PackageName(firmwareFixture with{InstallerUrl="https://download.lenovo.com/a.b.exe"})),"ambiguous package filename blocked");
Check(FirmwareInstallPolicy.BlockReason(firmwareReport,firmwareFixture,firmwareReport,installDiagnostics)==null,"preliminary installer policy satisfied");
Check(FirmwareInstallPolicy.BlockReason(firmwareReport,firmwareFixture,firmwareReport with{InstalledBios="changed"},installDiagnostics)!=null,"changed local BIOS blocks installer");
Check(FirmwareInstallPolicy.BlockReason(firmwareReport,firmwareFixture,firmwareReport,installDiagnostics with{Checks=installDiagnostics.Checks.Where(c=>c.Name!="Power").ToArray()})!=null,"missing required diagnostic blocks installer");
Check(FirmwareInstallPolicy.BlockReason(firmwareReport,firmwareFixture,firmwareReport,installDiagnostics with{Checks=installDiagnostics.Checks.Select(c=>c.Name=="BitLocker"?c with{Status="Review"}:c).ToArray()})!=null,"active or suspended encryption blocks launch pilot");
var lowerFixture=firmwareFixture with{Comparison="Lower revision (review)"};
var lowerCatalog=firmwareReport with{Candidates=[lowerFixture]};
Check(FirmwareInstallPolicy.BlockReason(lowerCatalog,lowerFixture,lowerCatalog,installDiagnostics)!=null,"downgrade blocked");
Check(FirmwareInstallPolicy.PinsMatch(new string('A',64),new string('B',64),new string('a',64),new string('b',64)),"independent package and signer pins");
Check(!FirmwareInstallPolicy.PinsMatch(new string('A',64),new string('B',64),new string('A',64),new string('C',64)),"signer mismatch blocks");
var silentPlan=new FirmwareSilentPlan(1,"ThinkCentre-Flash-SCCM","12AB","M3AKT19A",
    firmwareFixture.Id,firmwareFixture.Version,new string('A',64),new string('B',64),new string('C',64),
    [new("Flash.cmd",100,new string('D',64)),new("image.bin",100,new string('E',64))]);
FirmwareSilentPolicy.Validate(silentPlan);
Check(FirmwareSilentPolicy.Command("ThinkPad-WINUPTP").Arguments.SequenceEqual(new[]{"-s"}),"ThinkPad fixed silent arguments");
Check(FirmwareSilentPolicy.Command("ThinkCentre-Flash-SCCM").Arguments.SequenceEqual(new[]{"/quiet","/sccm"}),"desktop fixed silent arguments");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.Command("custom.exe")),"no arbitrary silent command");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.Validate(silentPlan with{Files=[new("../Flash.cmd",100,new string('D',64))]})),"silent traversal blocked");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.Validate(silentPlan with{Files=[new("Flash.cmd",100,new string('D',64)),new("flash.CMD",100,new string('E',64))]})),"case duplicate payload blocked");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.Validate(silentPlan with{Files=[new("Other.exe",100,new string('D',64))]})),"exact vendor entry point required");
Check(FirmwareSilentPolicy.SameFiles(silentPlan.Files,silentPlan.Files.Reverse().ToArray()),"payload order irrelevant");
Check(!FirmwareSilentPolicy.SameFiles(silentPlan.Files,[silentPlan.Files[0]]),"missing payload blocked");
Check(FirmwareSilentPolicy.Family("ThinkCentre","ThinkCentre M90q")=="ThinkCentre","silent family detected");
Check(FirmwareSilentPolicy.Family("ThinkPad","ThinkStation")==null,"ambiguous silent family blocked");
Check(FirmwareSilentPolicy.Interpret(FirmwareSilentPolicy.Command("ThinkPad-WINUPTP"),1).ExitCode==3010,"documented WINUPTP silent success requires restart");
Check(FirmwareSilentPolicy.Interpret(FirmwareSilentPolicy.Command("ThinkCentre-Flash-SCCM"),0).ExitCode==3,"unknown desktop return semantics not declared success");
Check(FirmwareSilentPolicy.Interpret(FirmwareSilentPolicy.Command("ThinkPad-WINUPTP"),5).ExitCode==3,"unknown vendor exit not success");
Check(FirmwareSilentPolicy.ExtractArguments(@"C:\BIOS Package\Payload").SequenceEqual(
    new[]{"/VERYSILENT","/EXTRACT=YES","/NORESTART",@" /DIR=C:\BIOS Package\Payload".TrimStart()}),
    "extract-only arguments preserve spaces and prevent requested reboot");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.ExtractArguments(@"\\server\share\Payload")),"no UNC extraction");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.ExtractArguments(@"C:\BIOS\Other")),"require dedicated payload directory");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.ExtractArguments(@"C:\BIOS%TEMP%\Payload")),"no variable expansion in extraction destination");
Check(FirmwareRejected(()=>FirmwareSilentPolicy.ExtractArguments("C:\\BIOS\"\\Payload")),"reject quote in extraction destination");
var verifyTime=new DateTimeOffset(2026,1,1,10,0,0,TimeSpan.Zero);
string verifyDevice=FirmwareVerification.DeviceFingerprint("cfc61e2c-7cf7-4eaf-9f84-a9b1f3bbd5f0")!;
string verifyDigest=new string('F',64);
var verifyBefore=new FirmwareBootObservation("12AB",silentPlan.InstalledBios,verifyDevice,verifyTime.AddHours(-1),verifyTime);
var verifyIntent=new FirmwareVerificationIntent(2,"Silent",verifyTime.AddSeconds(1),verifyDigest,silentPlan,verifyBefore);
var verifyAfter=verifyBefore with{LastBootUtc=verifyTime.AddMinutes(3),ObservedUtc=verifyTime.AddMinutes(4),BiosVersion=silentPlan.TargetVersion};
Check(FirmwareVerification.DeviceFingerprint("CFC61E2C-7CF7-4EAF-9F84-A9B1F3BBD5F0")==verifyDevice,"canonical device fingerprint");
Check(FirmwareVerification.DeviceFingerprint("00000000-0000-0000-0000-000000000000")==null,"reject zero UUID");
Check(FirmwareVerification.DeviceFingerprint("ffffffff-ffff-ffff-ffff-ffffffffffff")==null,"reject unset UUID");
Check(FirmwareVerification.DeviceFingerprint("not-uuid")==null,"reject malformed UUID");
Check(FirmwareVerification.SameVersion("M3AKT20A","M3AKT20A (1.20)"),"matching full image identifier");
Check(!FirmwareVerification.SameVersion("M3AKT20A","M4AKT20A"),"different BIOS family");
Check(!FirmwareVerification.SameVersion("Unknown","Unknown"),"unknown BIOS rejected");
Check(!FirmwareVerification.SameVersion("M3AKT20A M3AKT21A","M3AKT20A"),"ambiguous image identifiers");
Check(FirmwareVerification.ValidateBefore(silentPlan,verifyBefore)==null,"valid before observation");
Check(FirmwareVerification.ValidateBefore(silentPlan with{TargetVersion=silentPlan.InstalledBios},verifyBefore)!=null,"same target blocked");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter).ExitCode==0,"expected BIOS after later boot");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{LastBootUtc=verifyBefore.LastBootUtc}).ExitCode==3,"same boot awaits restart");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{BiosVersion=verifyBefore.BiosVersion}).Status=="SourceVersionStillPresent","source remains after restart");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{BiosVersion="M3AKT21A"}).ExitCode==4,"wrong target not accepted");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{DeviceHash=new string('A',64)}).ExitCode==2,"different device rejected");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{MachineType="12AC"}).ExitCode==2,"different machine type");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent,verifyAfter with{LastBootUtc=verifyTime}).ExitCode==2,"boot before intent rejected");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent with{Schema=1},verifyAfter).ExitCode==2,"legacy journal blocked");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent with{PlanSha256=new string('B',64)},verifyAfter).ExitCode==2,"changed manifest pin");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent with{Plan=silentPlan with{Files=[silentPlan.Files[0]]}},verifyAfter).ExitCode==2,"changed journal payload");
Check(FirmwareVerification.Evaluate(silentPlan,verifyDigest,verifyIntent with{Plan=silentPlan with{Files=silentPlan.Files.Reverse().ToArray()}},verifyAfter,1).VendorExitCode==1,"equivalent payload and vendor exit retained");
string peWmi="Microsoft-Windows-WinPE-WMI-Package~31bf3856ad364e35~amd64~~10.0.26100.1 | Installed | Feature Pack";
string peNetFx="Microsoft-Windows-WinPE-NetFX-Package~31bf3856ad364e35~amd64~~10.0.26100.1 | Installed | Feature Pack";
Check(WinPeInjectionPolicy.HasRequiredPackages(peWmi+"\r\n"+peNetFx),"required neutral WinPE components");
Check(!WinPeInjectionPolicy.HasRequiredPackages(peWmi),"missing NetFX rejected");
Check(!WinPeInjectionPolicy.HasRequiredPackages(peWmi+"\n"+peNetFx.Replace("Installed","Install Pending")),"pending component rejected");
Check(!WinPeInjectionPolicy.HasRequiredPackages(peWmi+"\n"+peNetFx.Replace("amd64","arm64")),"wrong component architecture rejected");
Check(!WinPeInjectionPolicy.HasRequiredPackages(peWmi+"\n"+peNetFx.Replace("~~","~en-US~")),"language satellite not sufficient");
Check(!WinPeInjectionPolicy.HasRequiredPackages(peWmi+"\n"+peWmi+"\n"+peNetFx),"ambiguous duplicate component rejected");
var injectionFixture=new WimReport(1,1,1,1,1000,[new(1,"WinPE","9","WindowsPE","")],[]);
Check(WinPeInjectionPolicy.BlockReason(injectionFixture)==null,"eligible AMD64 boot WIM");
Check(WinPeInjectionPolicy.BlockReason(injectionFixture with{BootIndex=0})!=null,"nonbootable image rejected");
Check(WinPeInjectionPolicy.BlockReason(injectionFixture with{Images=[new(1,"Setup","9","Client","")]})!=null,"non-PE image rejected");
Check(WinPeInjectionPolicy.SameImageLayout(injectionFixture,injectionFixture with{FileSize=2000}),"edited image size may change");
Check(!WinPeInjectionPolicy.SameImageLayout(injectionFixture,injectionFixture with{Images=[new(1,"Other","9","WindowsPE","")]}),"unexpected image layout rejected");
string peIntl="Image Version : 10.0.26100.1742\r\nDefault system UI language : en-US\r\nInstalled language(s): en-US\r\nInstalled language(s): he-IL";
var peInternational=WinPeAdkPolicy.International(peIntl);
Check(peInternational.Languages.SequenceEqual(new[]{"en-us","he-il"}),"WinPE language inventory");
var peMissing=WinPeAdkPolicy.Missing(peInternational,[]);
Check(peMissing.Select(p=>p.RelativePath).SequenceEqual(new[]{"WinPE-WMI.cab","en-us/WinPE-WMI_en-us.cab","he-il/WinPE-WMI_he-il.cab","WinPE-NetFX.cab","en-us/WinPE-NetFX_en-us.cab","he-il/WinPE-NetFX_he-il.cab"}),"WMI first then NetFX including languages");
var peStorageChain=WinPeAdkPolicy.Missing(peInternational,[],true);
Check(peStorageChain.Where(c=>c.Language=="").Select(c=>c.Component)
    .SequenceEqual(new[]{"WMI","NetFX","Scripting","PowerShell","StorageWMI"}),"Microsoft StorageWMI dependency order");
Check(peStorageChain.Length==15&&peStorageChain.Any(c=>c.RelativePath=="he-il/WinPE-StorageWMI_he-il.cab"),"all installed image languages included");
Check(WinPeAdkPolicy.CanIncludeStorageWmi(peInternational,[],_=>true),"complete optional USB detection chain selected");
Check(!WinPeAdkPolicy.CanIncludeStorageWmi(peInternational,[],c=>c.RelativePath!="he-il/WinPE-PowerShell_he-il.cab"),"one missing dependency language disables entire optional chain");
Check(!WinPeAdkPolicy.CanIncludeStorageWmi(peInternational,[],c=>c.Component!="StorageWMI"),"StorageWMI absence keeps WMI/NetFX-only baseline");
var peStorageInfo="Package Identity : "+peWmi.Split('|')[0].Trim().Replace("-WMI-Package","-StorageWMI-Package")+"\nApplicable : Yes";
Check(WinPeAdkPolicy.ValidateCab(peStorageInfo,peStorageChain.Single(c=>c.Component=="StorageWMI"&&c.Language==""),peInternational.ImageVersion,null)==new Version(10,0,26100,1),
    "matching optional StorageWMI CAB validated");

var peInstalled=WinPeAdkPolicy.Packages(peWmi+"\n"+peNetFx);
Check(WinPeAdkPolicy.Missing(peInternational,peInstalled).Length==4,"skip installed neutral components");
Check(FirmwareRejected(()=>WinPeAdkPolicy.International(peIntl.Replace("Installed language(s): en-US","Installed language(s): fr-FR"))),"missing default language rejected");
Check(FirmwareRejected(()=>WinPeAdkPolicy.Packages(peWmi.Replace("Installed","Install Pending"))),"pending ADK component rejected");
Check(FirmwareRejected(()=>WinPeAdkPolicy.Packages(peWmi+"\n"+peWmi)),"ambiguous package versions rejected");
Check(FirmwareRejected(()=>WinPeAdkPolicy.Missing(peInternational,WinPeAdkPolicy.Packages(peWmi.Replace("26100","22621")))),"wrong image build rejected");
string peCabInfo="Package Identity : "+peWmi.Split('|')[0].Trim()+"\nApplicable : Yes";
Check(WinPeAdkPolicy.ValidateCab(peCabInfo,peMissing[0],peInternational.ImageVersion,null)==new Version(10,0,26100,1),"ADK matching base build accepted despite servicing revision");
Check(FirmwareRejected(()=>WinPeAdkPolicy.ValidateCab(peCabInfo.Replace("Applicable : Yes","Applicable : No"),peMissing[0],peInternational.ImageVersion,null)),"DISM applicability required");
Check(FirmwareRejected(()=>WinPeAdkPolicy.ValidateCab(peCabInfo.Replace("26100","22621"),peMissing[0],peInternational.ImageVersion,null)),"wrong ADK build blocked");
Check(FirmwareRejected(()=>WinPeAdkPolicy.ValidateCab(peCabInfo,peMissing[1],peInternational.ImageVersion,new Version(10,0,26100,1))),"neutral CAB cannot substitute language CAB");
string peLanguageInfo=peCabInfo.Replace("amd64~~","amd64~en-US~");
Check(WinPeAdkPolicy.ValidateCab(peLanguageInfo,peMissing[1],peInternational.ImageVersion,new Version(10,0,26100,1))==new Version(10,0,26100,1),"matching language CAB version");
Check(FirmwareRejected(()=>WinPeAdkPolicy.ValidateCab(peLanguageInfo,peMissing[1],peInternational.ImageVersion,new Version(10,0,26100,2))),"satellite and neutral must have identical package versions");
Check(WinPeIsoPolicy.ValidMediaPath("efi/boot/bootx64.efi"),"valid ISO media path");
Check(!WinPeIsoPolicy.ValidMediaPath("../boot.wim"),"ISO path traversal rejected");
Check(!WinPeIsoPolicy.ValidMediaPath("boot/file:stream"),"ISO stream path rejected");
Check(WinPeIsoPolicy.Arguments().Contains("-bootdata:2#p0,e,betfsboot.com#pEF,e,befisys.bin"),"fixed BIOS and UEFI boot images");
byte[] isoCatalogFixture=new byte[48*2048];
int isoDescriptor=16*2048,isoTerminator=17*2048,isoCatalog=20*2048;
"CD001"u8.CopyTo(isoCatalogFixture.AsSpan(isoDescriptor+1));
"EL TORITO SPECIFICATION"u8.CopyTo(isoCatalogFixture.AsSpan(isoDescriptor+7));
isoCatalogFixture[isoDescriptor+71]=20;
isoCatalogFixture[isoTerminator]=255;
"CD001"u8.CopyTo(isoCatalogFixture.AsSpan(isoTerminator+1));
isoCatalogFixture[isoCatalog]=1;
isoCatalogFixture[isoCatalog+30]=0x55;isoCatalogFixture[isoCatalog+31]=0xaa;
ushort isoChecksum=unchecked((ushort)-(1+0xaa55));
System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(isoCatalogFixture.AsSpan(isoCatalog+28,2),isoChecksum);
void FixtureBootEntry(int offset,int lba)
{
    isoCatalogFixture[isoCatalog+offset]=0x88;
    isoCatalogFixture[isoCatalog+offset+6]=4;
    isoCatalogFixture[isoCatalog+offset+8]=(byte)lba;
}
FixtureBootEntry(32,24);
isoCatalogFixture[isoCatalog+64]=0x91;isoCatalogFixture[isoCatalog+65]=0xef;
isoCatalogFixture[isoCatalog+66]=1;FixtureBootEntry(96,32);
Check(WinPeIsoPolicy.HasDualBootCatalog(new MemoryStream(isoCatalogFixture)),"valid structural dual-boot catalog");
isoCatalogFixture[isoCatalog+65]=0;
Check(!WinPeIsoPolicy.HasDualBootCatalog(new MemoryStream(isoCatalogFixture)),"missing UEFI boot entry rejected");
isoCatalogFixture[isoCatalog+65]=0xef;isoCatalogFixture[isoCatalog+28]^=1;
Check(!WinPeIsoPolicy.HasDualBootCatalog(new MemoryStream(isoCatalogFixture)),"invalid boot catalog checksum rejected");
isoCatalogFixture[isoCatalog+28]^=1;isoCatalogFixture[isoCatalog+104]=255;
Check(!WinPeIsoPolicy.HasDualBootCatalog(new MemoryStream(isoCatalogFixture)),"out-of-range boot image rejected");
Check(!WinPeIsoPolicy.HasDualBootCatalog(new MemoryStream(new byte[100])),"truncated ISO rejected");
Check(WinPeIsoPolicy.ValidBatchPath(@"C:\Program Files (x86)\Windows Kits\10"),"ADK standard path supports spaces and parentheses");
var adkWrapper=WinPeIsoPolicy.AdkBatch(@"C:\Program Files (x86)\Windows Kits\10\Deployment Tools\DandISetEnv.bat",
    WinPeIsoPolicy.BootExCommand(@"C:\ADK\MakeWinPEMedia.cmd",@"D:\PE Work",@"D:\PE Work\result.iso"));
Check(adkWrapper.IndexOf("set \"LBM_WORK=%~dp0\"",StringComparison.Ordinal)<adkWrapper.IndexOf("call \"",StringComparison.Ordinal)&&
    adkWrapper.Contains("cd /d \"%LBM_WORK%\"\r\nif errorlevel 1 exit /b 1\r\ncall \"C:\\ADK\\MakeWinPEMedia.cmd\"")&&
    adkWrapper.EndsWith("exit /b %errorlevel%\r\n"),"ADK wrapper captures original directory before environment and restores before MakeWinPEMedia");
Check(FirmwareRejected(()=>WinPeIsoPolicy.AdkBatch(@"C:\ADK\unexpected.bat","echo fixture")),"ADK wrapper requires exact environment script");

Check(!WinPeIsoPolicy.ValidBatchPath(@"C:\PE%TEMP%\Image"),"batch expansion rejected");
Check(!WinPeIsoPolicy.ValidBatchPath(@"C:\PE!VAR!\Image"),"delayed expansion rejected");
Check(!WinPeIsoPolicy.ValidBatchPath(@"C:\PE&whoami"),"batch metacharacters rejected");
Check(WinPeIsoPolicy.BootExCommand(@"C:\ADK\MakeWinPEMedia.cmd",@"C:\PE Work",@"C:\PE Work\result.iso")==
    "call \"C:\\ADK\\MakeWinPEMedia.cmd\" /ISO /F \"C:\\PE Work\" \"C:\\PE Work\\result.iso\" /bootex","official silent ISO bootex command");
Check(FirmwareRejected(()=>WinPeIsoPolicy.BootExCommand(@"C:\ADK\other.cmd",@"C:\PE",@"C:\PE\result.iso")),"only approved MakeWinPEMedia entry point");
Check(FirmwareRejected(()=>WinPeIsoPolicy.BootExCommand(@"C:\ADK\MakeWinPEMedia.cmd",@"C:\PE",@"C:\PE\result&.iso")),"unsafe ISO output rejected");
Check(WinPeIsoPolicy.IsBootExLoader("EFI/BOOT/BOOTX64.EFI")&&!WinPeIsoPolicy.IsBootExLoader("sources/boot.wim"),"only named EFI loaders may change");
Check(DirectoryInventoryPolicy.ValidFqdn("pc01.example.invalid"),"remote domain FQDN accepted");
Check(!DirectoryInventoryPolicy.ValidFqdn("192.0.2.1"),"remote IP blocked");
Check(!DirectoryInventoryPolicy.ValidFqdn(@"\\pc01\root\wmi"),"arbitrary UNC namespace blocked");
Check(!DirectoryInventoryPolicy.ValidFqdn("pc01"),"unqualified remote name blocked");
Check(!DirectoryInventoryPolicy.ValidFqdn("test.localhost"),"localhost alias blocked");
Check(!DirectoryInventoryPolicy.ValidFqdn("pc_.example.invalid"),"invalid DNS label blocked");
Check(DirectoryInventoryPolicy.ComputerFilter("PC-01")=="(&(objectCategory=computer)(name=PC-01*))","fixed literal LDAP filter");
Check(FirmwareRejected(()=>DirectoryInventoryPolicy.ComputerFilter("*)(objectClass=*)")),"LDAP filter injection blocked");
Check(FirmwareRejected(()=>DirectoryInventoryPolicy.ComputerFilter("")),"unbounded LDAP search blocked");
Check(DirectoryInventoryPolicy.DomainFromDn("DC=example,DC=invalid")=="example.invalid","domain naming context parsed");
Check(DirectoryInventoryPolicy.DomainFromDn("OU=Test,DC=example,DC=invalid")==null,"non-domain naming context rejected");
Check(DirectoryInventoryPolicy.ValidSearchBase("OU=Clients,DC=example,DC=invalid","DC=example,DC=invalid"),"OU inside domain");
Check(!DirectoryInventoryPolicy.ValidSearchBase("DC=other,DC=invalid","DC=example,DC=invalid"),"foreign search base blocked");
Check(DirectoryInventoryPolicy.InDomain("pc01.example.invalid","example.invalid"),"DNS domain boundary");
Check(!DirectoryInventoryPolicy.InDomain("pc01.notexample.invalid","example.invalid"),"lookalike domain rejected");
var adFixture=new DirectoryComputer("PC01","pc01.example.invalid","CN=PC01,DC=example,DC=invalid","Windows 11",true);
Check(DirectoryInventoryPolicy.Eligible(adFixture,"example.invalid"),"enabled matching AD object");
Check(!DirectoryInventoryPolicy.Eligible(adFixture with{Enabled=false},"example.invalid"),"disabled AD object not eligible");
Check(!DirectoryInventoryPolicy.Eligible(adFixture with{DnsHostName="other.example.invalid"},"example.invalid"),"name mismatch not eligible");
Check(DirectoryInventoryPolicy.IdentityMatches("pc01.example.invalid","PC01","example.invalid",true),"remote identity match");
Check(!DirectoryInventoryPolicy.IdentityMatches("pc01.example.invalid","PC02","example.invalid",true),"remote name mismatch");
Check(!DirectoryInventoryPolicy.IdentityMatches("pc01.example.invalid","PC01","example.invalid",false),"non-domain host blocked");
Check(DirectoryInventoryPolicy.KerberosAuthority("PC01.example.invalid")=="Kerberos:HOST/pc01.example.invalid","fixed Kerberos authority");

Check(RemoteWmiDiagnostics.Describe(@"root\cimv2: connect",unchecked((int)0x80070005)).Contains("HRESULT 0x80070005")&&
    RemoteWmiDiagnostics.Describe(@"root\cimv2: connect",unchecked((int)0x80070005)).Contains("DCOM remote access"),"remote access denial includes connection stage and exact HRESULT");
Check(RemoteWmiDiagnostics.Describe(@"root\wmi: query",unchecked((int)0x80041003)).Contains("Remote Enable"),"WMI access denial points to namespace and provider");
Check(RemoteWmiDiagnostics.Describe("connect",unchecked((int)0x800706BA)).Contains("RPC server unavailable"),"remote RPC unavailable distinguished");
Check(RemoteWmiDiagnostics.Describe("connect",unchecked((int)0x80090322)).Contains("HOST SPN"),"remote Kerberos principal mismatch distinguished");
Check(RemoteWmiDiagnostics.Describe("query",unchecked((int)0x80041010)).Contains("WMI class not found"),"remote class absent distinguished");
Check(RemoteWmiDiagnostics.Describe("query",unchecked((int)0x80004005)).Contains("Unclassified failure")&&
    RemoteWmiDiagnostics.Describe("query",unchecked((int)0x80004005)).Contains("No local fallback; no authentication downgrade."),"unknown failure not misclassified");

var domainSessionAccount=RemoteDomainAccount.Parse("EXAMPLE.INVALID","operator");
Check(domainSessionAccount.Login=="operator@example.invalid"&&domainSessionAccount.Allows("pc01.example.invalid"),"domain short account normalization");
Check(!domainSessionAccount.Allows("pc01.other.example.invalid")&&!domainSessionAccount.Allows("pc01.other.invalid")&&
    !domainSessionAccount.Allows("192.0.2.1"),"domain session exact DNS scope, no IP");
var qualifiedAccount=RemoteDomainAccount.Parse("example.invalid",@"EXAMPLE\operator");
Check(qualifiedAccount.LdapDomain=="EXAMPLE"&&qualifiedAccount.LdapUser=="operator","qualified domain login");
Check(RemoteDomainAccount.Parse("example.invalid","operator@example.invalid").LdapDomain=="","explicit UPN supported");
bool badDomainAccount=false;
try{_=RemoteDomainAccount.Parse("example.invalid","operator@");}catch(ArgumentException){badDomainAccount=true;}
Check(badDomainAccount,"invalid UPN rejected");
Check(RemoteWmiDiagnostics.SingleLine("Access is denied.\r\n.")=="Access is denied","remote exception extra line break and punctuation removed");

var applyFixture=new Inventory("LENOVO","12AB","BIOS1",0,
    ["Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_GetBiosSelections"],
    [new("WakeOnLAN","Disable","WakeOnLAN,Disable"),new("SecureBoot","Enable","SecureBoot,Enable")],[],DateTimeOffset.UtcNow);
string? ApplyReason(Setting? setting,string? value,bool fromApi=true,bool admin=true,bool attempted=false,Inventory? inv=null)=>
    ApplyAvailability.Reason(inv??applyFixture,setting,value,["Enable","Disable"],fromApi,admin,false,attempted);
Check(ApplyReason(null,null)=="Select a BIOS setting.","apply availability: select first");
Check(ApplyReason(applyFixture.Settings[1],"Disable")!.Contains("outside the permitted"),"apply availability: read-only security setting");
Check(ApplyReason(applyFixture.Settings[0],"Enable",admin:false)!.Contains("administrator"),"apply availability: administrator required");
Check(ApplyReason(applyFixture.Settings[0],"Enable",fromApi:false)!.Contains("Read choices"),"apply availability: explicit selections");
Check(ApplyReason(applyFixture.Settings[0],null)!.Contains("Select a new value"),"apply availability: choose a value");
Check(ApplyReason(applyFixture.Settings[0],"Disable")=="No change necessary.","apply availability: no-op blocked");
Check(ApplyReason(applyFixture.Settings[0],"Enable",inv:applyFixture with{Warnings=["Fixture warning"]})!.Contains("warnings"),"apply availability: warnings block");
Check(ApplyReason(applyFixture.Settings[0],"Enable",attempted:true)!.Contains("already attempted"),"apply availability: prior attempt blocks");
Check(ApplyReason(applyFixture.Settings[0],"Enable")==null,"apply availability: permitted change ready");
Check(ApplyAvailability.Reason(applyFixture,applyFixture.Settings[0],null,[],true,true,false,false)!.Contains("no selectable values"),"apply availability: empty firmware choices explained");
Check(Policy.Validate(applyFixture with{Settings=[..applyFixture.Settings,new("wakeonlan","Disable","wakeonlan,Disable")]},change,choices)=="Setting missing or ambiguous.","apply rejects case-insensitive duplicate firmware names");
Check(DirectoryNavigation.ParentDn(@"OU=Lab\, West,OU=Clients,DC=example,DC=invalid")=="OU=Clients,DC=example,DC=invalid","escaped comma OU parent");
Check(DirectoryNavigation.ParentDn(@"OU=Lab\2C West,DC=example,DC=invalid")=="DC=example,DC=invalid","hex-escaped comma OU parent");
Check(DirectoryNavigation.ParentDn(@"OU=Lab\\,DC=example,DC=invalid")=="DC=example,DC=invalid","escaped backslash OU parent");
Check(DirectoryNavigation.ParentDn("OU=Broken\\")==null,"incomplete DN escape rejected");
Check(DirectoryNavigation.IsChild("OU=Lab,OU=Clients,DC=example,DC=invalid","OU=Clients,DC=example,DC=invalid","DC=example,DC=invalid"),"immediate OU child");
Check(!DirectoryNavigation.IsChild("OU=Sub,OU=Lab,OU=Clients,DC=example,DC=invalid","OU=Clients,DC=example,DC=invalid","DC=example,DC=invalid"),"grandchild rejected");
Check(!DirectoryNavigation.IsChild("OU=Lab,DC=other,DC=invalid","DC=other,DC=invalid","DC=example,DC=invalid"),"foreign OU rejected");
Check(DirectoryNavigation.ValidNode(new("Computers","CN=Computers,DC=example,DC=invalid","Container"),"DC=example,DC=invalid","DC=example,DC=invalid"),"default computer container accepted");
Check(!DirectoryNavigation.ValidNode(new("Users","CN=Users,DC=example,DC=invalid","Unknown"),"DC=example,DC=invalid","DC=example,DC=invalid"),"unknown directory node rejected");
Check(DirectoryNavigation.NormalizeController(@"\\DC01.example.invalid","example.invalid")=="dc01.example.invalid","DC Locator UNC normalization");
Check(DirectoryNavigation.NormalizeController(@"\\192.0.2.1","example.invalid")==null,"DC Locator IP rejected");
Check(DirectoryNavigation.NormalizeController(@"\\dc.other.invalid","example.invalid")==null,"wrong-domain locator candidate rejected");
Check(DirectoryNavigation.ControllerChoices("dc01.example.invalid","example.invalid",["DC01.example.invalid","dc02.example.invalid","dc.other.invalid"])
    .SequenceEqual(new[]{"dc01.example.invalid","dc02.example.invalid"}),"deduplicated same-domain DC candidates");
var remoteTargets=new[]{"PC01.example.invalid","pc02.example.invalid","pc03.example.invalid"};
Check(RemoteBatchInventory.Targets([remoteTargets[0],remoteTargets[0].ToLowerInvariant(),remoteTargets[1]]).SequenceEqual(new[]{"pc01.example.invalid","pc02.example.invalid"}),"batch deduplicates explicit FQDNs");
Check(FirmwareRejected(()=>RemoteBatchInventory.Targets(["*.example.invalid"])),"batch wildcard rejected");
Check(FirmwareRejected(()=>RemoteBatchInventory.Targets([])),"empty batch rejected");
Check(FirmwareRejected(()=>RemoteBatchInventory.Targets(Enumerable.Range(0,201).Select(i=>$"pc{i}.example.invalid"))),"batch target limit");
int remoteActive=0,remotePeak=0;var remoteGate=new object();
var remoteBatchTest=await RemoteBatchInventory.RunAsync(remoteTargets,2,target=>{
    lock(remoteGate){remoteActive++;remotePeak=Math.Max(remotePeak,remoteActive);}
    try
    {
        Thread.Sleep(20);
        return new RemoteInventoryReport(target.StartsWith("pc02")?"NotLenovo":"Complete","fixture",target);
    }
    finally{lock(remoteGate)remoteActive--;}
});
Check(remotePeak>=1&&remotePeak<=2,"bounded batch concurrency");
Check(remoteBatchTest.Status=="Complete"&&remoteBatchTest.CompleteCount==2&&remoteBatchTest.NonLenovoCount==1&&remoteBatchTest.ExitCode==0,"batch counts non-Lenovo as not applicable");
Check(remoteBatchTest.Results.Select(r=>r.Target).SequenceEqual(remoteTargets.Select(t=>t.ToLowerInvariant())),"batch result order stable");
var remoteFaultTest=await RemoteBatchInventory.RunAsync(remoteTargets,1,target=>{
    if(target.StartsWith("pc01"))throw new IOException("fixture");
    if(target.StartsWith("pc02"))return new RemoteInventoryReport("Complete","wrong target","other.example.invalid");
    return new RemoteInventoryReport("Partial","fixture",target);
});
Check(remoteFaultTest.Status=="Partial"&&remoteFaultTest.IncompleteCount==3&&remoteFaultTest.ExitCode==3,"batch isolates failed and mismatched scans");
using(var remoteCancel=new CancellationTokenSource())
{
    int remoteCalls=0;
    var remoteCancelTest=await RemoteBatchInventory.RunAsync(remoteTargets,1,target=>{
        remoteCalls++;remoteCancel.Cancel();
        return new RemoteInventoryReport("Complete","fixture",target);
    },cancellationToken:remoteCancel.Token);
    Check(remoteCalls==1&&remoteCancelTest.CompleteCount==1&&remoteCancelTest.NotStartedCount==2&&remoteCancelTest.ExitCode==130,"cancel preserves active result and stops queue");
}
using(var remotePreCancel=new CancellationTokenSource())
{
    remotePreCancel.Cancel();
    var remotePreCancelled=await RemoteBatchInventory.RunAsync(remoteTargets,4,_=>throw new InvalidOperationException(),
        cancellationToken:remotePreCancel.Token);
    Check(remotePreCancelled.NotStartedCount==3&&remotePreCancelled.ExitCode==130,"pre-cancelled batch invokes no provider");
}
var fleetStart=DateTimeOffset.UtcNow;
RemoteInventoryReport FleetRow(int number,Inventory? inventory,string status="Complete")=>
    new(status,"fixture",$"fleet{number}.example.invalid",inventory);
RemoteBatchReport FleetBatch(params RemoteInventoryReport[] rows)=>
    new("Complete","fixture",fleetStart,fleetStart.AddMinutes(1),4,rows);
var fleetProfile=SmartProfiles.Capture(valid,"Reference",[valid.Settings[0].Name]);
var fleetMatched=FleetCompliance.Compare(FleetBatch(FleetRow(1,valid)),fleetProfile);
Check(fleetMatched.ExitCode==0&&fleetMatched.Compliant==1&&fleetMatched.Results[0].Matched==1,"fleet exact profile match");
var fleetChanged=FleetCompliance.Compare(FleetBatch(FleetRow(1,changed)),fleetProfile);
Check(fleetChanged.ExitCode==4&&fleetChanged.NonCompliant==1&&fleetChanged.Results[0].Changed==1,"fleet profile value deviation");
var fleetMixed=FleetCompliance.Compare(FleetBatch(
    FleetRow(1,valid),FleetRow(2,changed),FleetRow(3,valid with{BiosVersion="OTHER"}),
    FleetRow(4,valid with{Model="Other Model"}),FleetRow(5,null,"Unavailable"),
    FleetRow(6,valid with{Manufacturer="Other"},"NotLenovo")),fleetProfile);
Check(fleetMixed.Status=="ReviewRequired"&&fleetMixed.Compliant==1&&fleetMixed.NonCompliant==1&&
    fleetMixed.Review==3&&fleetMixed.NotApplicable==1&&fleetMixed.ExitCode==3,"fleet aggregate retains incomplete and not applicable targets");
Check(fleetMixed.Groups.Sum(g=>g.Total)==6&&fleetMixed.Groups.Length==4,"fleet grouping by model and BIOS");
Check(fleetMixed.Results[2].Status=="ReviewBios"&&fleetMixed.Results[3].Status=="ReviewModel","firmware and model mismatches separate");
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,valid with{Warnings=["partial"]})),fleetProfile)
    .Results.Single().Status=="NotEvaluated","warnings cannot pass compliance");
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,null,"NotStarted")),fleetProfile).ExitCode==3,"cancelled target not compliant");
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,valid with{Manufacturer="Other"},"NotLenovo")),fleetProfile)
    .Status=="NoComparableDevices","all non-Lenovo is not compliance success");
var fleetMissing=valid with{Settings=[new("Different","Enable","Different,Enable")]};
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,fleetMissing)),fleetProfile).Results[0].Missing==1,"missing exact name requires review");
var fleetDuplicate=valid with{Settings=[valid.Settings[0],new("wakeonlan","Enable","wakeonlan,Enable")]};
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,fleetDuplicate)),fleetProfile).Results[0].Ambiguous==1,"case collision not silently normalized");
var fleetExtra=valid with{Settings=[..valid.Settings,new("Extra","Enable","Extra,Enable")]};
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,fleetExtra)),fleetProfile).ExitCode==0,"profile compares selected values only");
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,fleetExtra)),valid).Results[0].Extra==1,"snapshot reports extra settings");
Check(FleetCompliance.Compare(FleetBatch(FleetRow(1,valid with{PasswordState=2})),fleetProfile).ExitCode==0,"password protection does not imply noncompliance");
Check(FirmwareRejected(()=>FleetCompliance.Compare(FleetBatch(FleetRow(1,valid),FleetRow(1,changed)),fleetProfile)),"duplicate fleet target rejected");
Check(FirmwareRejected(()=>FleetCompliance.Compare(FleetBatch(FleetRow(1,valid)),fleetDuplicate)),"ambiguous full reference rejected");
Check(FirmwareRejected(()=>FleetCompliance.Compare(FleetBatch(FleetRow(1,valid)),fleetProfile with{SourceBios="Unknown"})),"unknown reference firmware rejected");
var fleetLarge=valid with{Settings=Enumerable.Range(0,300).Select(i=>new Setting("Setting"+i,"Enable","Setting"+i+",Enable")).ToArray()};
var fleetLargeChanged=fleetLarge with{Settings=fleetLarge.Settings.Select(s=>s with{Value="Disable",Raw=s.Name+",Disable"}).ToArray()};
var fleetLimited=FleetCompliance.Compare(FleetBatch(FleetRow(1,fleetLargeChanged)),fleetLarge).Results.Single();
Check(fleetLimited.Changed==300&&fleetLimited.Differences.Length==256&&fleetLimited.DifferencesTruncated,"bounded detailed differences retain exact counts");
string deployHash=new string('A',64);
string deployTarget="fleet1.example.invalid";
var deployProfile=SmartProfiles.Capture(changed,"Deployment",["WakeOnLAN"]);
var deployReady=FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid,_=>choices);
Check(deployReady.Status=="Ready"&&deployReady.Plan?.Rows.Single().Status=="PilotCandidate","fleet plan uses firmware choices");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid,_=>["Disable"]).Status=="Blocked","unsupported fleet selection blocked");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid with{PasswordState=2},_=>choices).Status=="Blocked","protected BIOS excluded from deployment pilot");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid with{BiosVersion="Other"},_=>choices).Status=="Blocked","different firmware excluded");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,fleetDuplicate,_=>choices).Status=="Blocked","ambiguous aliases excluded");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,changed,_=>throw new Exception()).Status=="AlreadyMatched","matched target does not query choices");
Check(FleetProfileDeployment.SameInventory(valid,valid with{CapturedAt=DateTimeOffset.UtcNow}),"scan timestamp not part of configuration equality");
Check(!FleetProfileDeployment.SameInventory(valid,changed),"changed configuration detected");
var deployManifest=new FleetProfileManifest(1,DateTimeOffset.UtcNow,deployProfile,[deployReady]);
Check(FleetProfileDeployment.Select(deployManifest,deployTarget.ToUpperInvariant(),deployHash,DateTimeOffset.UtcNow)==deployReady,"exact local device plan selected");
Check(FirmwareRejected(()=>FleetProfileDeployment.Select(deployManifest,deployTarget,new string('B',64),DateTimeOffset.UtcNow)),"wrong UUID fingerprint rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.Select(deployManifest,"other.example.invalid",deployHash,DateTimeOffset.UtcNow)),"wrong computer rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.Select(deployManifest,deployTarget,deployHash,DateTimeOffset.UtcNow.AddHours(25))),"expired deployment manifest rejected");
using(var deployStream=new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(deployManifest,Codec.Json)))
{
    string deployDigest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(deployStream.ToArray()));
    Check(FleetProfileDeployment.LoadApproved(deployStream,deployDigest).ReadyCount==1,"pinned manifest round trip");
    Check(FirmwareRejected(()=>FleetProfileDeployment.LoadApproved(deployStream,new string('F',64))),"modified manifest pin rejected");
}
var deployDuplicates=await FleetProfileDeployment.PlanAsync(deployProfile,["fleet1.example.invalid","fleet2.example.invalid"],
    (target,profile)=>FleetProfileDeployment.Prepare(target,deployHash,profile,valid,_=>choices));
Check(deployDuplicates.ReadyCount==0&&deployDuplicates.BlockedCount==2,"duplicate device fingerprints blocked");
using(var deployCancelled=new CancellationTokenSource())
{
    deployCancelled.Cancel();
    var skipped=await FleetProfileDeployment.PlanAsync(deployProfile,[deployTarget],(_,_)=>throw new Exception(),
        cancellation:deployCancelled.Token);
    Check(skipped.Targets.Single().Status=="NotStarted","cancelled plan invokes no remote read");
}
string deployExportDir=Path.Combine(Path.GetTempPath(),"LBM-Export-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(deployExportDir);
try
{
    string deployExportPath=Path.Combine(deployExportDir,"manifest.json");
    var deployExport=FleetProfileDeployment.Export(deployExportPath,deployManifest);
    Check(deployExport.ReadyCount==1&&deployExport.BlockedCount==0,"fleet export counts");
    using(var deployFile=File.OpenRead(deployExportPath))
        Check(FleetProfileDeployment.LoadApproved(deployFile,deployExport.Sha256).ReadyCount==1,"fleet export exact bytes match reported hash");
    bool deployOverwriteBlocked=false;
    try{FleetProfileDeployment.Export(deployExportPath,deployManifest);}
    catch(IOException){deployOverwriteBlocked=true;}
    Check(deployOverwriteBlocked,"fleet export never overwrites");
    using(var deployFile=File.OpenRead(deployExportPath))
        Check(FleetProfileDeployment.LoadApproved(deployFile,deployExport.Sha256).ReadyCount==1,"existing export preserved");
}
finally{Directory.Delete(deployExportDir,true);}
var fleetSvpReady=FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,authSettingInventory,_=>choices,true);
Check(fleetSvpReady.Status=="Ready"&&fleetSvpReady.Plan?.AuthorizationMode=="ExistingSVP"&&
    fleetSvpReady.SvpInterface=="Opcode"&&fleetSvpReady.SvpState==2,"fleet existing SVP opcode plan");
var fleetLegacyInventory=authSettingInventory with{Classes=[..valid.Classes,"Lenovo_SetBiosPassword"]};
var fleetLegacyReady=FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,fleetLegacyInventory,_=>choices,true);
Check(fleetLegacyReady.Status=="Ready"&&fleetLegacyReady.SvpInterface=="Legacy","fleet legacy SVP plan");
Check(!FleetProfileDeployment.SameAuthorization(fleetSvpReady,fleetLegacyReady),"fleet changed SVP interface rejected");
Check(!FleetProfileDeployment.SameAuthorization(fleetSvpReady,fleetSvpReady with{SvpState=3}),"fleet changed password mask rejected");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid,_=>choices,true).Status=="Blocked","explicit existing SVP requires SVP");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,authSettingInventory with{PasswordState=130},_=>choices,true).Status=="Blocked","fleet certificate protection excluded");
var fleetProtectedManifest=await FleetProfileDeployment.PlanAsync(deployProfile,[deployTarget],
    (target,profile)=>FleetProfileDeployment.Prepare(target,deployHash,profile,authSettingInventory,_=>choices,true));
Check(fleetProtectedManifest.Schema==2&&fleetProtectedManifest.ReadyCount==1,"protected fleet manifest schema");
var routeNow=DateTimeOffset.UtcNow;
Check(FleetProfileDeployment.Dispatch(deployManifest,deployTarget,deployHash,routeNow).Status=="EligibleForLocalValidation","dispatch eligible password-free route");
Check(FleetProfileDeployment.Dispatch(deployManifest,"outside.example.invalid",new string('C',64),routeNow) is {Status:"NotTargeted",ExitCode:0},"dispatch skips non-targeted device");
Check(FleetProfileDeployment.Dispatch(deployManifest,"renamed.example.invalid",deployHash,routeNow).Status=="Blocked","dispatch blocks renamed device fingerprint");
Check(FleetProfileDeployment.Dispatch(deployManifest,deployTarget,new string('C',64),routeNow).Status=="Blocked","dispatch blocks mismatched fingerprint");
Check(FleetProfileDeployment.Dispatch(deployManifest,deployTarget,deployHash,routeNow.AddHours(25)).Status=="Blocked","dispatch blocks expired manifest");
Check(FleetProfileDeployment.Dispatch(fleetProtectedManifest,deployTarget,deployHash,routeNow) is {Status:"SvpRequired",ExitCode:3},"dispatch does not attempt SVP");
Check(FleetProfileDeployment.Dispatch(deployManifest with{Targets=[new(deployTarget,"Blocked","Fixture")]},deployTarget,deployHash,routeNow).Status=="Blocked","dispatch blocks ineligible row");
string observationPin=new string('D',64);
var observed=FleetProfileObservations.Observe(deployManifest,observationPin,deployTarget,deployHash,changed,routeNow);
Check(observed.Status=="ObservedMatched"&&observed.Matched==1,"profile observation reads matching current values");
Check(FleetProfileObservations.Observe(deployManifest,observationPin,deployTarget,deployHash,valid,routeNow).Status=="Differences","profile observation reports mismatched value");
Check(FleetProfileObservations.Observe(deployManifest,observationPin,deployTarget,deployHash,changed with{Warnings=["fixture"]},routeNow).Status=="Unavailable","profile observation blocks incomplete inventory");
Check(FirmwareRejected(()=>FleetProfileObservations.Validate(observed with{ManifestSha256=new string('E',64)},deployManifest,observationPin,routeNow)),"profile observation wrong pin rejected");
string observationFolder=Path.Combine(Path.GetTempPath(),"LBM-ProfileObs-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(observationFolder);
try
{
    Check(FleetProfileObservations.Import(observationFolder,deployManifest,observationPin,routeNow).Devices.Single().Status=="Waiting","profile dashboard shows missing reports");
    File.WriteAllBytes(Path.Combine(observationFolder,"Profile-first.json"),System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(observed,Codec.Json));
    Check(FleetProfileObservations.Import(observationFolder,deployManifest,observationPin,routeNow).Devices.Single().Status=="ObservedMatched","profile dashboard imports matching report");
    File.WriteAllBytes(Path.Combine(observationFolder,"Profile-conflict.json"),System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(observed with{Settings=[new("WakeOnLAN","Different")]},Codec.Json));
    File.WriteAllText(Path.Combine(observationFolder,"Profile-bad.json"),"{");
    var observationDashboard=FleetProfileObservations.Import(observationFolder,deployManifest,observationPin,routeNow);
    Check(observationDashboard.Devices.Single().Status=="ConflictingReports"&&observationDashboard.RejectedFiles==1,"profile dashboard isolates conflicts and malformed files");
    string profileSpool=Path.Combine(observationFolder,"spool"),profileDevice=Path.Combine(observationFolder,deployTarget);
    Directory.CreateDirectory(profileSpool);Directory.CreateDirectory(profileDevice);
    var later=observed with{CapturedUtc=routeNow.AddSeconds(1)};
    string queuedProfile=FleetProfileReportDelivery.Save(profileSpool,later,deployManifest,observationPin,routeNow,true);
    Check(FleetProfileReportDelivery.Save(profileSpool,later,deployManifest,observationPin,routeNow,true)==queuedProfile,"profile spool repeat is idempotent");
    Check(!FleetProfileReportDelivery.DeliverPending(queuedProfile,profileDevice,deployTarget,deployManifest,new string('E',64),routeNow,()=>{},()=>throw new Exception("Unexpected delivery"))&&File.Exists(queuedProfile),"other profile manifest stays queued");
    bool offlineProfile=false;
    try{FleetProfileReportDelivery.DeliverPending(queuedProfile,profileDevice,deployTarget,deployManifest,observationPin,routeNow,()=>{},()=>throw new IOException("offline"));}catch(IOException){offlineProfile=true;}
    Check(offlineProfile&&File.Exists(queuedProfile),"profile report survives destination failure");
    Check(FleetProfileReportDelivery.DeliverPending(queuedProfile,profileDevice,deployTarget,deployManifest,observationPin,routeNow,()=>{},()=>{})&&!File.Exists(queuedProfile),"profile report removed from spool only after delivery");
    var latestProfileRow=FleetProfileObservations.Import(observationFolder,deployManifest,observationPin,routeNow).Devices.Single();
    Check(latestProfileRow.Status=="ObservedMatched"&&latestProfileRow.Settings.SequenceEqual(later.Settings),"profile dashboard imports latest device-folder report with per-setting details");
    File.Copy(Directory.GetFiles(profileDevice).Single(),Path.Combine(profileDevice,"Profile-invalid-name.json"));
    Check(FleetProfileObservations.Import(observationFolder,deployManifest,observationPin,routeNow).RejectedFiles==2,"device folder digest mismatch rejected");
    string reportPlanFolder=Path.Combine(observationFolder,"report-plan");Directory.CreateDirectory(reportPlanFolder);
    var profileReportingPlan=ProfileReportingPlanner.Create(deployManifest,observationPin,"dc.example.invalid","example.invalid",
        [new(deployTarget,"S-1-5-21-1-2-3-1001")],@"\\files.example.invalid\ProfileReports",
        @"C:\TrustedCli\LenovoBIOSManager.Cli.exe",@"C:\TrustedManifests\Manifest.json",@"C:\TrustedProfileSpool",routeNow);
    var reportingSpec=ProfileReportingPlanner.Rebuild(profileReportingPlan,routeNow);
    Check(reportingSpec.Arguments.StartsWith("fleet-profile-publish ")&&profileReportingPlan.Folders.Length==1,
        "profile setup reconstructs reporting-only task");
    Check(ProfileReportingPlanner.Select(profileReportingPlan,deployManifest,deployTarget,deployHash)?.Target==deployTarget,
        "profile setup selects pinned device");
    Check(ProfileReportingPlanner.Select(profileReportingPlan,deployManifest,"other.example.invalid",new string('B',64)) is null,
        "profile setup skips non-targeted device");
    Check(FirmwareRejected(()=>ProfileReportingPlanner.Select(profileReportingPlan,deployManifest,deployTarget,new string('B',64))),
        "profile setup rejects changed identity");
    Check(FirmwareRejected(()=>ProfileReportingPlanner.Rebuild(profileReportingPlan with{ClientArguments="fleet-profile-dispatch apply"},routeNow)),
        "profile setup rejects non-reporting action");
    Check(FirmwareRejected(()=>ProfileReportingPlanner.Validate(profileReportingPlan,routeNow.AddHours(73))),
        "profile reporting plan expires");
    string profileReportingPin=ProfileReportingPlanner.Export(reportPlanFolder,profileReportingPlan,routeNow);
    Check(ProfileReportingPlanner.Load(Path.Combine(reportPlanFolder,"ProfileReportingPlan.json"),profileReportingPin,routeNow).TaskName==reportingSpec.TaskName,
        "profile reporting plan export and pinned load");
}
finally{Directory.Delete(observationFolder,true);}
var autoMode=FleetProfileAuthorization.AutoDetect;
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid,_=>choices,autoMode).Plan?.AuthorizationMode=="PasswordFree","auto fleet planning detects password-free BIOS");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,authSettingInventory,_=>choices,autoMode).SvpInterface=="Opcode","auto fleet planning detects existing SVP");
int autoBlockedReads=0;
string[] AutoBlockedChoices(string name){autoBlockedReads++;return choices;}
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,valid with{PasswordState=null},AutoBlockedChoices,autoMode).Status=="Blocked","auto fleet planning blocks unknown protection");
Check(FleetProfileDeployment.Prepare(deployTarget,deployHash,deployProfile,authSettingInventory with{PasswordState=130},AutoBlockedChoices,autoMode).Status=="Blocked"&&autoBlockedReads==0,"auto fleet planning blocks certificate protection without querying choices");
var mixedAuthManifest=await FleetProfileDeployment.PlanAsync(deployProfile,[deployTarget,"fleet2.example.invalid"],
    (target,profile)=>FleetProfileDeployment.Prepare(target,target==deployTarget?deployHash:new string('B',64),profile,
        target==deployTarget?valid:authSettingInventory,_=>choices,autoMode));
Check(mixedAuthManifest.Schema==2&&mixedAuthManifest.ReadyCount==2&&
    mixedAuthManifest.Targets.Select(r=>r.Plan?.AuthorizationMode).SequenceEqual(new[]{"PasswordFree","ExistingSVP"}),
    "auto planning creates mixed authorization manifest with per-device mode");
Check(FirmwareRejected(()=>FleetProfileDeployment.Validate(fleetProtectedManifest with{Schema=1})),"schema 1 cannot authorize protected plan");
Check(FirmwareRejected(()=>FleetProfileDeployment.Validate(fleetProtectedManifest with{Targets=[fleetSvpReady with{SvpInterface=null}]})),"missing protected mode blocked");
Check(FirmwareRejected(()=>FleetProfileDeployment.Validate(fleetProtectedManifest with{Targets=[fleetSvpReady with{SvpState=130}]})),"invalid protected mask blocked");
Check(FleetProfileDeployment.ReadSvp(new StringReader("TestOnly1\r\n"),authSettingCapability)=="TestOnly1","bounded stdin CRLF");
Check(FleetProfileDeployment.ReadSvp(new StringReader("TestOnly1"),authSettingCapability)=="TestOnly1","stdin EOF without newline");
Check(FirmwareRejected(()=>FleetProfileDeployment.ReadSvp(new StringReader("TestOnly1\nExtra"),authSettingCapability)),"multiple password lines rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.ReadSvp(new StringReader(new string('A',65)),authSettingCapability)),"oversized SVP rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.ReadSvp(new StringReader("Test;1"),authSettingCapability)),"opcode delimiter rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.ReadSvp(new StringReader(""),authSettingCapability)),"empty SVP rejected");
Check(FirmwareRejected(()=>FleetProfileDeployment.ReadSvp(new StringReader("Test!1"),authLegacy)),"legacy punctuation rejected");
Check(FleetFirmwareReview.WindowsClientVersion("10.0.19045","1","19045")=="10","fleet Windows 10 client");
Check(FleetFirmwareReview.WindowsClientVersion("10.0.26100","1","26100")=="11","fleet Windows 11 client");
Check(FleetFirmwareReview.WindowsClientVersion("10.0.26100","3","26100")==null,"fleet server not a client");
Check(FleetFirmwareReview.WindowsClientVersion("10.0.26100","1","19045")==null,"fleet inconsistent build rejected");
Check(FleetFirmwareReview.WindowsClientVersion("6.3.9600","1","9600")==null,"fleet unsupported operating system");
int fleetCatalogCalls=0;
var fleetFirmwareTargets=new[]{"pc1.example.invalid","pc2.example.invalid","pc3.example.invalid","pc4.example.invalid"};
var fleetFirmwareResult=await FleetFirmwareReview.RunAsync(fleetFirmwareTargets,t=>t.StartsWith("pc3")?
    new FleetFirmwareDevice(t,"NotLenovo","fixture"):t.StartsWith("pc4")?
    new FleetFirmwareDevice(t,"Unavailable","fixture"):
    new FleetFirmwareDevice(t,"Complete","fixture","12AB0001US","12AB","11",t.StartsWith("pc1")?"M3AKT19A":"M3AKT20A"),
    (mt,os,token)=>{Interlocked.Increment(ref fleetCatalogCalls);return Task.FromResult(firmwareReport);});
Check(fleetCatalogCalls==1&&fleetFirmwareResult.Groups.Length==1,"one catalog request per machine type and OS");
Check(fleetFirmwareResult.ReviewCount==1&&fleetFirmwareResult.SameImageCount==1,"comparison recalculated for each device");
Check(fleetFirmwareResult.Results[0].Candidates.Single().Comparison=="Higher revision (review)"&&
    fleetFirmwareResult.Results[1].Candidates.Single().Comparison=="Same image code","fleet per-device revision hints");
Check(fleetFirmwareResult.NotApplicableCount==1&&fleetFirmwareResult.IncompleteCount==1&&fleetFirmwareResult.ExitCode==3,"fleet incomplete target retained");
var fleetWrongCatalog=await FleetFirmwareReview.RunAsync([fleetFirmwareTargets[0]],t=>
    new FleetFirmwareDevice(t,"Complete","fixture","12AB0001US","12AB","11","M3AKT19A"),
    (mt,os,token)=>Task.FromResult(firmwareReport with{MachineType="12AC"}));
Check(fleetWrongCatalog.Results.Single().Status=="CatalogIncomplete","mismatched catalog rejected");
var fleetWrongMachine=await FleetFirmwareReview.RunAsync([fleetFirmwareTargets[0]],t=>
    new FleetFirmwareDevice(t,"Complete","fixture","12AC0001US","12AB","11","M3AKT19A"),
    (mt,os,token)=>throw new InvalidOperationException("must not query"));
Check(fleetWrongMachine.Groups.Length==0&&fleetWrongMachine.Results.Single().Status=="InventoryUnavailable","inconsistent machine type excluded");
var fleetEmptyCatalog=await FleetFirmwareReview.RunAsync([fleetFirmwareTargets[0]],t=>
    new FleetFirmwareDevice(t,"Complete","fixture","12AB0001US","12AB","11","M3AKT19A"),
    (mt,os,token)=>Task.FromResult(firmwareReport with{Status="NoCatalogCandidates",Candidates=[]}));
Check(fleetEmptyCatalog.NoCatalogCount==1&&fleetEmptyCatalog.SameImageCount==0,"empty catalog does not mean up to date");
using(var fleetFirmwareCancel=new CancellationTokenSource())
{
    fleetFirmwareCancel.Cancel();
    var skippedReview=await FleetFirmwareReview.RunAsync([fleetFirmwareTargets[0]],_=>throw new Exception(),
        (_,_,_)=>throw new Exception(),cancellation:fleetFirmwareCancel.Token);
    Check(skippedReview.ExitCode==130&&skippedReview.Results.Single().Status=="NotStarted","cancelled firmware review performs no queries");
}
var queueNames=new[]{"qa.example.invalid","qb.example.invalid","qc.example.invalid"};
var queueBefore=DateTimeOffset.UtcNow.AddHours(-1);
FleetFirmwareDevice QueueDevice(string target)
{
    int i=Array.IndexOf(queueNames,target);
    string fingerprint=new string((char)('A'+i),64);
    return new(target,"Complete","fixture","12AB0001US","12AB","11","M3AKT19A",
        new("12AB","M3AKT19A",fingerprint,queueBefore,DateTimeOffset.UtcNow));
}
var queueReview=await FleetFirmwareReview.RunAsync(queueNames,QueueDevice,(_,_,_)=>Task.FromResult(firmwareReport));
var queueNow=DateTimeOffset.UtcNow;
var queuePlan=FirmwareQueue.Create(queueReview,"12AB","11","test-bios",cachePackagePin,cacheSignerPin,1,1,queueNow);
Check(queuePlan.Targets.Select(t=>t.Wave).SequenceEqual(new[]{1,2,3}),"pilot followed by bounded waves");
string queueExportPath=Path.Combine(Path.GetTempPath(),"LBM-queue-"+Guid.NewGuid().ToString("N")+".json");
try
{
    string queueExportHash=FirmwareQueue.Export(queueExportPath,queuePlan,queueNow);
    var queueLoaded=FirmwareQueue.Load(queueExportPath,queueExportHash,queueNow);
    Check(queueLoaded.Targets.SequenceEqual(queuePlan.Targets)&&queueLoaded.Package==queuePlan.Package,"exported queue pinned round trip");
    bool queueOverwriteRejected=false;
    try{FirmwareQueue.Export(queueExportPath,queuePlan,queueNow);}catch(IOException){queueOverwriteRejected=true;}
    Check(queueOverwriteRejected,"queue export never overwrites");
    Check(FirmwareRejected(()=>FirmwareQueue.Load(queueExportPath,new string('D',64),queueNow)),"incorrect queue export digest rejected");
    Check(FirmwareQueue.Load(queueExportPath,queueExportHash,queueNow).Targets.Length==3,"rejected overwrite preserves reviewed bytes");
}
finally{if(File.Exists(queueExportPath))File.Delete(queueExportPath);}
Check(queuePlan.Targets.Select(t=>t.Target).SequenceEqual(queueNames),"deterministic wave order");
Check(FirmwareRejected(()=>FirmwareQueue.Create(queueReview,"12AB","11","test-bios",cachePackagePin,cacheSignerPin,0,1,queueNow)),"invalid pilot size");
Check(FirmwareRejected(()=>FirmwareQueue.Validate(queuePlan,queueNow.AddDays(8))),"expired queue blocked");
Check(FirmwareRejected(()=>FirmwareQueue.Validate(queuePlan with{Targets=queuePlan.Targets.Select(t=>t with{Wave=1}).ToArray()},queueNow)),"altered waves blocked");
var queueMissing=queueReview with{Results=queueReview.Results.Select(r=>r with{Device=r.Device with{Boot=null}}).ToArray()};
Check(FirmwareRejected(()=>FirmwareQueue.Create(queueMissing,"12AB","11","test-bios",cachePackagePin,cacheSignerPin,1,1,queueNow)),"missing boot identity excludes candidates");
var queueDuplicate=queuePlan with{Targets=queuePlan.Targets.Select(t=>t with{Before=t.Before with{DeviceHash=cachePackagePin}}).ToArray()};
Check(FirmwareRejected(()=>FirmwareQueue.Validate(queueDuplicate,queueNow)),"duplicate physical fingerprint blocked");
FleetFirmwareDevice QueueCurrent(string target,bool updated=false,bool rebooted=false)
{
    var t=queuePlan.Targets.Single(t=>t.Target==target);
    string version=updated?"M3AKT20A":"M3AKT19A";
    var boot=t.Before with{BiosVersion=version,LastBootUtc=rebooted?queueNow.AddMinutes(1):t.Before.LastBootUtc,ObservedUtc=queueNow.AddMinutes(2)};
    return new(target,"Complete","fixture",t.Model,"12AB","11",version,boot);
}
var queueInitial=await FirmwareQueue.CheckAsync(queuePlan,t=>QueueCurrent(t),queueNow);
Check(queueInitial.Status=="ReviewWave"&&queueInitial.WaveForReview==1,"pilot wave shown first");
var queueNext=await FirmwareQueue.CheckAsync(queuePlan,t=>QueueCurrent(t,t==queueNames[0],t==queueNames[0]),queueNow.AddMinutes(2));
Check(queueNext.WaveForReview==2&&queueNext.Results[0].Status=="TargetVersionObserved","next wave only after observed pilot version and restart");
var queueHold=await FirmwareQueue.CheckAsync(queuePlan,t=>QueueCurrent(t,false,t==queueNames[0]),queueNow.AddMinutes(2));
Check(queueHold.Status=="Hold"&&queueHold.WaveForReview is null,"source after restart holds waves");
var queueNoBoot=await FirmwareQueue.CheckAsync(queuePlan,t=>QueueCurrent(t,t==queueNames[0]),queueNow.AddMinutes(2));
Check(queueNoBoot.Status=="Hold","target version without later boot holds");
var queueIdentity=await FirmwareQueue.CheckAsync(queuePlan,t=>{
    var d=QueueCurrent(t);
    return t==queueNames[0]?d with{Boot=d.Boot! with{DeviceHash=new string('F',64)}}:d;
},queueNow.AddMinutes(2));
Check(queueIdentity.Status=="Hold","device replacement holds wave");
var queueDone=await FirmwareQueue.CheckAsync(queuePlan,t=>QueueCurrent(t,true,true),queueNow.AddMinutes(2));
Check(queueDone.Status=="CompleteObserved"&&queueDone.WaveForReview is null,"all target versions observed after boot");
var jobNow=queueNow.AddMinutes(2);
var waveJob=FirmwareWaveJobs.Create(queuePlan,cachePackagePin,queueInitial,@"\\server.example.org\BIOS",queueNow,jobNow);
Check(waveJob.Wave==1&&waveJob.QueueSha256==cachePackagePin,"stage job selects current pilot wave");
var approvedWavePlan=silentPlan with{PackageSha256=cachePackagePin,SignerSha256=cacheSignerPin};
var localWaveDevice=QueueCurrent(queueNames[0]);
var localWaveBefore=localWaveDevice.Boot!;
string? WaveExecutionReason(FirmwareWaveJob job,FleetFirmwareDevice device,FirmwareBootObservation before,FirmwareSilentPlan plan,
    FirmwareCatalogReport catalog,FirmwareCandidate candidate,DateTimeOffset now)=>
    FirmwareWaveExecution.BlockReason(job,device,before,plan,catalog,candidate,now);
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport,firmwareFixture,jobNow)==null,"matching approved wave manifest and identity");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan with{PackageSha256=new string('D',64)},firmwareReport,firmwareFixture,jobNow)!=null,"different manifest package blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan with{SignerSha256=new string('D',64)},firmwareReport,firmwareFixture,jobNow)!=null,"different manifest signer blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan with{InstalledBios="M3AKT18A"},firmwareReport,firmwareFixture,jobNow)!=null,"different approved source BIOS blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan with{TargetVersion="M3AKT21A"},firmwareReport,firmwareFixture,jobNow)!=null,"different approved target BIOS blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport,firmwareFixture with{ReadmeUrl="https://download.lenovo.com/changed.txt"},jobNow)!=null,"changed package metadata blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport with{WindowsVersion="10"},firmwareFixture,jobNow)!=null,"different reviewed OS blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport with{Status="Partial"},firmwareFixture,jobNow)!=null,"partial reviewed catalog blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore with{DeviceHash=new string('F',64)},approvedWavePlan,firmwareReport,firmwareFixture,jobNow)!=null,"changed final physical identity blocked");
Check(WaveExecutionReason(waveJob,QueueCurrent(queueNames[1]),QueueCurrent(queueNames[1]).Boot!,approvedWavePlan,firmwareReport,firmwareFixture,jobNow)!=null,"other wave cannot execute");
Check(WaveExecutionReason(waveJob,QueueCurrent(queueNames[0],false,true),QueueCurrent(queueNames[0],false,true).Boot!,approvedWavePlan,firmwareReport,firmwareFixture,jobNow)!=null,"normal restart invalidates execution snapshot");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport,firmwareFixture,jobNow.AddMinutes(3))!=null,"stale final boot observation blocked");
Check(WaveExecutionReason(waveJob,localWaveDevice,localWaveBefore,approvedWavePlan,firmwareReport,firmwareFixture,jobNow.AddHours(25))!=null,"expired wave execution blocked");
Check(FirmwareWaveExecution.AttemptName(cachePackagePin.ToLowerInvariant(),cacheSignerPin)==FirmwareWaveExecution.AttemptName(cachePackagePin,cacheSignerPin.ToLowerInvariant()),"attempt name stable across digest case");
Check(FirmwareWaveExecution.AttemptName(cachePackagePin,cacheSignerPin)!=FirmwareWaveExecution.AttemptName(cachePackagePin,new string('D',64)),"different exact package has separate reservation");
Check(FirmwareRejected(()=>FirmwareWaveExecution.AttemptName("invalid",cachePackagePin)),"invalid journal identity blocked");
var reportingAccounts=new[]{new FirmwareReportingAccount(queueNames[0],"S-1-5-21-123-456-789-1001")};
FirmwareReportingPlan MakeReportingPlan(FirmwareReportingAccount[] accounts,string share=@"\\server.example.org\Reports",
    string exe=@"C:\Program Files\LenovoBIOSManager\LenovoBIOSManager.Cli.exe",FirmwareSilentPlan? manifest=null)=>
    FirmwareReportingPlanner.Create(waveJob,verifyDigest,manifest??approvedWavePlan,cacheSignerPin,"dc.example.invalid",
        "example.invalid",accounts,share,exe,@"C:\ProgramData\LenovoBIOSManager\Job.json",
        @"C:\ProgramData\LenovoBIOSManager\ReportSpool",jobNow.AddDays(2));
var reportPlan=MakeReportingPlan(reportingAccounts);
Check(reportPlan.Folders.Length==1&&reportPlan.Folders[0].ComputerSid==reportingAccounts[0].Sid,"plan binds exact computer SID and wave");
// Provisioning is deliberately limited to a server in the same domain.
var infraPlan=MakeReportingPlan(reportingAccounts,@"\\files.example.invalid\Reports");
FirmwareReportingInfrastructurePolicy.Validate(infraPlan,infraPlan.CreatedUtc);
Check(FirmwareReportingInfrastructurePolicy.Server(infraPlan)=="files.example.invalid","explicit infrastructure server");
Check(FirmwareReportingInfrastructurePolicy.Destination(@"D:\Protected",infraPlan)==@"D:\Protected\Reports","new dedicated share root");
Check(FirmwareReportingInfrastructurePolicy.AccountsMatch(infraPlan,reportingAccounts),"fresh account matches reviewed SID");
Check(!FirmwareReportingInfrastructurePolicy.AccountsMatch(infraPlan,[new(queueNames[0],"S-1-5-21-123-456-789-1002")]),"recreated account rejected");
Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Validate(infraPlan,infraPlan.TaskEndUtc)),"expired infrastructure plan rejected");
Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Validate(reportPlan,reportPlan.CreatedUtc)),"foreign reporting server rejected");
Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Validate(infraPlan with{Folders=[infraPlan.Folders[0] with{FolderName="other"}]},infraPlan.CreatedUtc)),"changed folder name rejected");
Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Destination(@"D:\Protected\..",infraPlan)),"invalid parent path rejected");

var domainPilotCalls=new List<string>();
var domainPilotIdentity=new DomainPilotIdentity(true,infraPlan.Folders[0].Target.Split('.')[0],infraPlan.Domain);
DomainPilotReport RunDomainPilot(FirmwareReportingPlan plan,DomainPilotIdentity localIdentity,
    bool system=true,FirmwareReportingAccount[]? accounts=null,bool failLdap=false,bool failSmb=false,bool failPlan=false)
{
    domainPilotCalls.Clear();
    return DomainPilotEvidence.Collect("0.1.0-preview.3",infraPlan.CreatedUtc,system,
        ()=>{domainPilotCalls.Add("plan");if(failPlan)throw new IOException("PrivateDomainFixture");return plan;},
        ()=>{domainPilotCalls.Add("identity");return localIdentity;},
        (controller,domain,target)=>{
            domainPilotCalls.Add("ldap");
            if(controller!=infraPlan.Controller||domain!=infraPlan.Domain||target!=infraPlan.Folders[0].Target)
                throw new Exception("Unexpected target");
            if(failLdap)throw new IOException("PrivateDomainFixture");
            return accounts??reportingAccounts;
        },
        path=>{
            domainPilotCalls.Add("smb");
            if(path!=infraPlan.Folders[0].UncPath||failSmb)throw new IOException("PrivateDomainFixture");
        });
}
var domainPilot=RunDomainPilot(infraPlan,domainPilotIdentity);
Check(domainPilot.Status=="Observed"&&domainPilot.ExitCode==0&&domainPilot.IdentityContext=="LocalSystem"&&
    domainPilot.Directory=="AccountMatched"&&domainPilot.SmbRead=="OwnFolderReadable"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity","ldap","smb"}),"domain pilot exact plan/account/own folder observations");
Check(domainPilot.SmbAuthentication=="NotVerified"&&domainPilot.SmbEncryption=="NotVerified"&&domainPilot.SmbWriteAndIsolation=="NotTested",
    "domain pilot never claims server-side authentication or write evidence");
string domainPilotJson=System.Text.Json.JsonSerializer.Serialize(domainPilot,Codec.Json);
Check(!domainPilotJson.Contains(infraPlan.Domain)&&!domainPilotJson.Contains(reportingAccounts[0].Sid),"domain pilot excludes domain and account identifiers");
domainPilot=RunDomainPilot(infraPlan,domainPilotIdentity,false);
Check(domainPilot.Status=="ReviewRequired"&&domainPilot.SmbRead=="RequiresLocalSystem"&&domainPilotCalls.SequenceEqual(new[]{"plan","identity","ldap"}),
    "user mode does not access SMB as machine identity");
Check(RunDomainPilot(infraPlan,domainPilotIdentity with{DomainJoined=false}).Status=="NotTargeted"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity"}),"workgroup does not access directory or share");
Check(RunDomainPilot(infraPlan,domainPilotIdentity with{Domain="other.example.invalid"}).Status=="Blocked"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity"}),"different domain blocked before network access");
Check(RunDomainPilot(infraPlan,domainPilotIdentity with{Host="unlisted-test-host"}).Status=="NotTargeted"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity"}),"non-target does not access directory or share");
Check(RunDomainPilot(infraPlan,domainPilotIdentity with{Host="invalid/name"}).Status=="ReviewRequired"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity"}),"malformed identity does not access directory or share");
Check(RunDomainPilot(infraPlan with{CreatedUtc=infraPlan.CreatedUtc.AddDays(-4),TaskEndUtc=infraPlan.TaskEndUtc.AddDays(-4)},domainPilotIdentity).Status=="Blocked"&&
    domainPilotCalls.SequenceEqual(new[]{"plan"}),"expired domain pilot plan rejected before identity");
Check(RunDomainPilot(infraPlan,domainPilotIdentity,failPlan:true).Plan=="Rejected"&&
    domainPilotCalls.SequenceEqual(new[]{"plan"}),"failed plan digest/parse stops before native calls");
Check(RunDomainPilot(infraPlan,domainPilotIdentity,accounts:[new(reportingAccounts[0].Target,"S-1-5-21-123-456-789-1002")]).Directory=="AccountMismatch"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity","ldap"}),"recreated computer SID blocks SMB");
Check(RunDomainPilot(infraPlan,domainPilotIdentity,accounts:[]).Directory=="AccountMismatch"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity","ldap"}),"missing account blocks SMB");
Check(RunDomainPilot(infraPlan,domainPilotIdentity,accounts:[reportingAccounts[0],reportingAccounts[0]]).Directory=="AccountMismatch"&&
    domainPilotCalls.SequenceEqual(new[]{"plan","identity","ldap"}),"ambiguous account blocks SMB");
domainPilot=RunDomainPilot(infraPlan,domainPilotIdentity,failLdap:true);
Check(domainPilot.Directory=="Unavailable"&&domainPilot.SmbRead=="NotTested"&&domainPilot.Status=="ReviewRequired"&&
    !System.Text.Json.JsonSerializer.Serialize(domainPilot).Contains("PrivateDomainFixture"),"LDAP failure redacted, no SMB attempt");
domainPilot=RunDomainPilot(infraPlan,domainPilotIdentity,failSmb:true);
Check(domainPilot.Directory=="AccountMatched"&&domainPilot.SmbRead=="Unavailable"&&domainPilot.Status=="ReviewRequired"&&
    !System.Text.Json.JsonSerializer.Serialize(domainPilot).Contains("PrivateDomainFixture"),"SMB failure redacted, not success");

var clientSetup=FirmwareClientSetupPolicy.Rebuild(infraPlan,infraPlan.CreatedUtc);
Check(clientSetup.TaskName==infraPlan.TaskName&&clientSetup.TaskXml==infraPlan.TaskXml,"client setup reconstructs exact fixed task");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml)==null,"health task matches template");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("firmware-publish-result","firmware-run-approved-wave"))!=null,"changed reporting action rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("IgnoreNew","Parallel"))!=null,"parallel task policy rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("PT2H","PT1H"))!=null,"changed interval rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("PT15M","PT1H"))!=null,"changed task limit rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("HighestAvailable","LeastPrivilege"))!=null,"changed run level rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,"<!DOCTYPE Task [<!ENTITY e SYSTEM 'file:///ignored'>]><Task>&e;</Task>")!=null,"DTD rejected");
Check(DeploymentHealthPolicy.TaskDifference(clientSetup,clientSetup.TaskXml.Replace("PT2M","PT120S"))==null,"equivalent delay accepted");
var healthFixture=new DeploymentHealthReport(jobNow,jobNow,"qa.example.invalid","LocalSystem",[new("DNS","Pass","fixture","fixture")],true);
Check(healthFixture.Status=="ChecksPassed"&&healthFixture.ExitCode==0,"health passing observations");
Check((healthFixture with{Completed=false}).ExitCode==2,"incomplete health blocked");
Check((healthFixture with{Checks=[]}).ExitCode==3,"empty health not passing");
Check((healthFixture with{Checks=[new("SMB","Review","fixture","fixture")]}).ExitCode==3,"uncertain health needs review");
Check((healthFixture with{Checks=[new("AD","Error","fixture","fixture")]}).ExitCode==2,"failed health blocked");
Check((healthFixture with{Cancelled=true}).ExitCode==130,"cancelled health");
Check((healthFixture with{Completed=false,NotTargeted=true}).Status=="NotTargeted","non-target health");

Check(clientSetup.JobPath==@"C:\ProgramData\LenovoBIOSManager\Job.json"&&clientSetup.Spool==@"C:\ProgramData\LenovoBIOSManager\ReportSpool","client setup extracts literal protected paths");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Rebuild(infraPlan with{TaskXml="<Task/>"},infraPlan.CreatedUtc)),"arbitrary task XML blocked");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Rebuild(infraPlan with{ClientArguments=infraPlan.ClientArguments.Replace("firmware-publish-result","firmware-run-approved-wave")},infraPlan.CreatedUtc)),"firmware execution not a reporting task");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Rebuild(infraPlan with{TaskName="OtherTask"},infraPlan.CreatedUtc)),"arbitrary task name rejected");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Rebuild(infraPlan with{ClientArguments=infraPlan.ClientArguments+" extra"},infraPlan.CreatedUtc)),"extra task argument rejected");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Rebuild(infraPlan,infraPlan.TaskEndUtc)),"expired task setup rejected");
Check(FirmwareClientSetupPolicy.Select(infraPlan,waveJob,QueueCurrent(queueNames[0]))?.Target==queueNames[0],"targeted client setup selected");
Check(FirmwareClientSetupPolicy.Select(infraPlan,waveJob,QueueCurrent(queueNames[0],true,true))?.Target==queueNames[0],"updated client can still report");
Check(FirmwareClientSetupPolicy.Select(infraPlan,waveJob,QueueCurrent(queueNames[1])) is null,"non-target client setup skipped");
var wrongSetupDevice=QueueCurrent(queueNames[0]);
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Select(infraPlan,waveJob,wrongSetupDevice with{Boot=wrongSetupDevice.Boot! with{DeviceHash=new string('F',64)}})),"changed client hardware rejected");
Check(FirmwareRejected(()=>FirmwareClientSetupPolicy.Select(infraPlan with{SourceBios="wrong"},waveJob,wrongSetupDevice)),"different job roster blocked");

string infraFixturePath=Path.Combine(Path.GetTempPath(),"LBM-infra-"+Guid.NewGuid().ToString("N")+".json");
try
{
    byte[] infraBytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(infraPlan,Codec.Json);
    File.WriteAllBytes(infraFixturePath,infraBytes);
    string infraDigest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(infraBytes));
    var loadedInfrastructure=FirmwareReportingInfrastructurePolicy.Load(infraFixturePath,infraDigest,infraPlan.CreatedUtc);
    Check(loadedInfrastructure.Folders.SequenceEqual(infraPlan.Folders)&&loadedInfrastructure.ReportShare==infraPlan.ReportShare,"pinned infrastructure plan round trip");
    Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Load(infraFixturePath,new string('D',64),infraPlan.CreatedUtc)),"wrong infrastructure plan digest blocked");
    Check(FirmwareRejected(()=>FirmwareReportingInfrastructurePolicy.Load(infraFixturePath,infraDigest,infraPlan.TaskEndUtc)),"historical infrastructure plan not applicable");
}
finally{if(File.Exists(infraFixturePath))File.Delete(infraFixturePath);}


Check(reportPlan.Folders[0].UncPath==@"\\server.example.org\Reports\"+queueNames[0],"plan uses isolated computer report folder");
Check(reportPlan.TaskEndUtc-reportPlan.CreatedUtc==TimeSpan.FromHours(72),"bounded reporting lifetime");
var taskDoc=System.Xml.Linq.XDocument.Parse(reportPlan.TaskXml);
System.Xml.Linq.XNamespace taskNs="http://schemas.microsoft.com/windows/2004/02/mit/task";
Check(taskDoc.Descendants(taskNs+"UserId").Single().Value=="S-1-5-18","report task runs as SYSTEM");
Check(taskDoc.Descendants(taskNs+"Command").Single().Value==reportPlan.ClientExe&&
    taskDoc.Descendants(taskNs+"Arguments").Single().Value.StartsWith("firmware-publish-result ",StringComparison.Ordinal)&&
    taskDoc.Descendants(taskNs+"Arguments").Single().Value.EndsWith(" --silent",StringComparison.Ordinal),"task action reporting only");
Check(taskDoc.Descendants(taskNs+"MultipleInstancesPolicy").Single().Value=="IgnoreNew","task prevents overlapping runs");
Check(taskDoc.Descendants(taskNs+"Interval").Single().Value=="PT2H","two-hour reporting schedule");
Check(FirmwareRejected(()=>MakeReportingPlan([])),"missing AD account rejected");
Check(FirmwareRejected(()=>MakeReportingPlan([new(queueNames[1],reportingAccounts[0].Sid)])),"wrong AD target rejected");
Check(FirmwareRejected(()=>MakeReportingPlan([new(queueNames[0],"S-1-5-18")])),"non-domain SID rejected");
Check(FirmwareRejected(()=>MakeReportingPlan(reportingAccounts,waveJob.ShareRoot)),"package share cannot be reporting share");
Check(FirmwareRejected(()=>MakeReportingPlan(reportingAccounts,exe:@"%TEMP%\\LenovoBIOSManager.Cli.exe")),"expanded path rejected");
Check(FirmwareRejected(()=>MakeReportingPlan(reportingAccounts,exe:@"C:\Tools\..\LenovoBIOSManager.Cli.exe")),"path traversal rejected");
Check(FirmwareRejected(()=>MakeReportingPlan(reportingAccounts,manifest:approvedWavePlan with{InstalledBios="M3AKT18A"})),"wrong source-specific manifest rejected");
Check(FirmwareRejected(()=>MakeReportingPlan(reportingAccounts,manifest:approvedWavePlan with{PackageSha256=new string('D',64)})),"wrong package manifest rejected");
string reportingExport=Path.Combine(Path.GetTempPath(),"LBM-reporting-plan-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(reportingExport);
try
{
    FirmwareReportingPlanner.Export(reportingExport,reportPlan);
    Check(File.ReadAllText(Path.Combine(reportingExport,"ReportingTask.xml"))==reportPlan.TaskXml&&
        Directory.GetFiles(reportingExport).Length==3,"complete reporting bundle exported");
    bool reportingOverwrite=false;
    try{FirmwareReportingPlanner.Export(reportingExport,reportPlan);}catch(IOException){reportingOverwrite=true;}
    Check(reportingOverwrite,"reporting bundle never overwrites");
}
finally{Directory.Delete(reportingExport,true);}

var reservedWave=new FirmwareWaveAttempt(1,jobNow,queueNames[0],1,verifyDigest,verifyDigest,cachePackagePin,localWaveBefore,@"C:\Trusted\Package");
var launchedWave=new FirmwareVerificationIntent(2,"Silent",jobNow.AddSeconds(10),verifyDigest,approvedWavePlan,
    localWaveBefore with{ObservedUtc=jobNow.AddSeconds(5)});
var resultBoot=localWaveBefore with{BiosVersion=approvedWavePlan.TargetVersion,LastBootUtc=jobNow.AddMinutes(2),ObservedUtc=jobNow.AddDays(2)};
var resultDevice=localWaveDevice with{BiosVersion=resultBoot.BiosVersion,Boot=resultBoot};
var resultTime=resultBoot.ObservedUtc;
await FirmwareUpdateSimulatorTests.RunAsync(Check,waveJob,approvedWavePlan,firmwareReport,firmwareFixture,localWaveDevice,verifyDigest,jobNow);
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice,verifyDigest,cachePackagePin,verifyDigest,resultTime)==null,"wave result remains readable after job expiry");
Check(FirmwareWaveResultPolicy.LaunchBlockReason(reservedWave,approvedWavePlan,launchedWave,resultBoot)==null,"launch and wave reservation match");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice,new string('D',64),cachePackagePin,verifyDigest,resultTime)!=null,"wrong job digest blocked");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice,verifyDigest,new string('D',64),verifyDigest,resultTime)!=null,"wrong package digest blocked");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice,verifyDigest,cachePackagePin,new string('D',64),resultTime)!=null,"wrong manifest digest blocked");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(null,resultDevice,verifyDigest,cachePackagePin,verifyDigest,resultTime)!=null,"missing reservation cannot verify");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave with{Schema=9},resultDevice,verifyDigest,cachePackagePin,verifyDigest,resultTime)!=null,"invalid reservation schema blocked");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice with{Target=queueNames[1]},verifyDigest,cachePackagePin,verifyDigest,resultTime)!=null,"changed domain name blocks result");
Check(FirmwareWaveResultPolicy.ReservationBlockReason(reservedWave,resultDevice with{Boot=resultBoot with{DeviceHash=new string('D',64)}},verifyDigest,cachePackagePin,verifyDigest,resultTime)!=null,"different physical device blocks result");
Check(FirmwareWaveResultPolicy.LaunchBlockReason(reservedWave,approvedWavePlan with{PackageSha256=new string('D',64)},launchedWave,resultBoot)!=null,"different launch package blocked");
Check(FirmwareWaveResultPolicy.LaunchBlockReason(reservedWave,approvedWavePlan,launchedWave with{PlanSha256=new string('D',64)},resultBoot)!=null,"different launch manifest blocked");
Check(FirmwareWaveResultPolicy.LaunchBlockReason(reservedWave,approvedWavePlan,launchedWave with{Before=launchedWave.Before with{LastBootUtc=jobNow.AddSeconds(1)}},resultBoot)!=null,"different original boot blocked");
Check(FirmwareWaveResultPolicy.LaunchBlockReason(reservedWave,approvedWavePlan,launchedWave with{CreatedUtc=jobNow.AddMinutes(6)},resultBoot)!=null,"unrelated delayed launch blocked");
Check(FirmwareVerification.Evaluate(approvedWavePlan,verifyDigest,launchedWave,resultBoot).Status=="TargetVersionObserved","matching observed target version after restart");
var dashVerification=FirmwareVerification.Evaluate(approvedWavePlan,verifyDigest,launchedWave,resultBoot);
var dashReport=new FirmwareWaveResultReport("TargetVersionObserved","fixture",0,resultTime,queueNames[0],1,
    verifyDigest,cachePackagePin,verifyDigest,dashVerification);
Check(FirmwareDashboard.InvalidReason(dashReport,resultTime)==null,"valid dashboard observation");
EnterpriseSimulatorTests.Run(Check,waveJob,infraPlan,dashReport,resultTime);
Check(FirmwareDashboard.InvalidReason(dashReport with{ExitCode=4},resultTime)!=null,"contradictory exit code blocked");
Check(FirmwareDashboard.InvalidReason(dashReport with{Verification=dashVerification with{CurrentBios=approvedWavePlan.InstalledBios}},resultTime)!=null,"contradictory target version blocked");
Check(FirmwareDashboard.InvalidReason(dashReport with{Verification=null},resultTime)!=null,"missing success evidence blocked");
Check(FirmwareDashboard.InvalidReason(dashReport with{Target="localhost"},resultTime)!=null,"invalid report target blocked");
Check(FirmwareDashboard.InvalidReason(dashReport with{CapturedUtc=resultTime.AddHours(1)},resultTime)!=null,"future report blocked");
var dashEvent=new FirmwareDashboardEvent(cachePackagePin,"one.json",dashReport);
var dashSnap=FirmwareDashboard.Summarize([dashEvent],[],0,false,resultTime);
Check(dashSnap.Observed==1&&dashSnap.Devices.Length==1,"dashboard observed computer count");
var dashConflict=FirmwareDashboard.Summarize([dashEvent,new(cacheSignerPin,"two.json",dashReport with{Status="ReviewRequired",ExitCode=3,Verification=null})],[],0,false,resultTime);
Check(dashConflict.Review==1&&dashConflict.Observed==0,"conflicting latest reports need review");
var dashMissing=FirmwareDashboard.Summarize([],[],0,false,resultTime,waveJob,verifyDigest);
Check(dashMissing.Missing==1&&dashMissing.Devices.Single().Target==queueNames[0],"pinned roster reports missing computer");
var dashFolder=Path.Combine(Path.GetTempPath(),"LBM-dash-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dashFolder);
try
{
    var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(dashReport,Codec.Json);
    File.WriteAllBytes(Path.Combine(dashFolder,"one.json"),bytes);
    File.WriteAllBytes(Path.Combine(dashFolder,"duplicate.json"),bytes);
    File.WriteAllText(Path.Combine(dashFolder,"bad.json"),"{}");
    var imported=FirmwareDashboard.Import(dashFolder,resultTime,waveJob,verifyDigest);
    Check(imported.Observed==1&&imported.Duplicates==1&&imported.Issues.Length==1&&imported.History.Length==1,"folder import deduplicates and isolates invalid files");
    Check(FirmwareDashboard.Summarize([dashEvent],[],0,false,resultTime.AddDays(2)).Devices.Single().Stale,"stale observation marked");
    Check(FirmwareReportDelivery.DeviceFolder(@"\\server.example.org\Reports",queueNames[0])==
        @"\\server.example.org\Reports\"+queueNames[0],"per-device report folder");
    Check(FirmwareRejected(()=>FirmwareReportDelivery.DeviceFolder(@"\\server.example.org\Reports",@"..\other")),"unsafe target blocked");
    Check(FirmwareReportDelivery.MatchesJob(dashReport,waveJob,verifyDigest),"historical report matches reviewed job");
    Check(!FirmwareReportDelivery.MatchesJob(dashReport with{Target=queueNames[1]},waveJob,verifyDigest),"other wave rejected");
    Check(!FirmwareReportDelivery.MatchesJob(dashReport with{PackageSha256=cacheSignerPin},waveJob,verifyDigest),"wrong package rejected");
    string deviceDir=Path.Combine(dashFolder,queueNames[0]);Directory.CreateDirectory(deviceDir);
    byte[] published=FirmwareReportDelivery.Encode(dashReport,resultTime);
    string publishedName=FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(published));
    string savedReport=FirmwareReportDelivery.PublishBytes(deviceDir,published);
    Check(Path.GetFileName(savedReport)==publishedName&&File.ReadAllBytes(savedReport).SequenceEqual(published),"atomic report publication");
    Check(FirmwareReportDelivery.PublishBytes(deviceDir,published)==savedReport&&Directory.GetFiles(deviceDir).Length==1,"exact repeat publication idempotent");
    Check(FirmwareReportDelivery.Decode(FirmwareReportDelivery.ReadBytes(savedReport),resultTime)==dashReport,"report round trip");
    File.WriteAllText(Path.Combine(deviceDir,".pending-test.tmp"),"{}");
    var delivered=FirmwareDashboard.Import(dashFolder,resultTime,waveJob,verifyDigest);
    Check(delivered.Observed==1&&delivered.Duplicates==2&&delivered.Issues.Length==1,"published reports deduplicated and temporary files ignored");
    string wrongDevice=Path.Combine(dashFolder,queueNames[1]);Directory.CreateDirectory(wrongDevice);
    File.WriteAllBytes(Path.Combine(wrongDevice,publishedName),published);
    File.WriteAllBytes(Path.Combine(deviceDir,FirmwareReportDelivery.FileName(cacheSignerPin)),published);
    delivered=FirmwareDashboard.Import(dashFolder,resultTime,waveJob,verifyDigest);
    Check(delivered.Observed==1&&delivered.Issues.Length==3,"wrong device folder and digest rejected even for duplicate bytes");
    string spoolFixture=Path.Combine(dashFolder,"spool");Directory.CreateDirectory(spoolFixture);
    string pendingFile=FirmwareReportDelivery.PublishBytes(spoolFixture,published,true);
    Check(Path.GetFileName(pendingFile)==FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(published),true),"durable pending name");
    File.WriteAllText(pendingFile,"conflict");
    Check(FirmwareRejected(()=>FirmwareReportDelivery.PublishBytes(spoolFixture,published,true))&&File.ReadAllText(pendingFile)=="conflict","conflicting existing pending file preserved");

}
finally{Directory.Delete(dashFolder,true);}



Check(FirmwareWaveJobs.Select(waveJob,QueueCurrent(queueNames[0]),jobNow).Status=="SelectedForStaging","correct local pilot selected");
Check(FirmwareWaveJobs.Select(waveJob,QueueCurrent(queueNames[1]),jobNow).Status=="NotTargeted","other wave not targeted");
Check(FirmwareWaveJobs.Select(waveJob,QueueCurrent(queueNames[0],false,true),jobNow).Status=="SelectedForStaging","normal later boot permits staging only");
Check(FirmwareWaveJobs.Select(waveJob,QueueCurrent(queueNames[0],true,true),jobNow).Status=="Blocked","changed BIOS blocks local staging");
var wrongJobDevice=QueueCurrent(queueNames[0]);
Check(FirmwareWaveJobs.Select(waveJob,wrongJobDevice with{Boot=wrongJobDevice.Boot! with{DeviceHash=new string('F',64)}},jobNow).Status=="Blocked","wrong UUID blocks staging");
Check(FirmwareWaveJobs.Select(waveJob,wrongJobDevice with{WindowsVersion="10"},jobNow).Status=="Blocked","wrong OS blocks staging");
Check(FirmwareWaveJobs.Select(waveJob,new FleetFirmwareDevice("elsewhere.example.invalid","NotLenovo","fixture"),jobNow).Status=="NotTargeted","non-target domain computer skipped");
Check(FirmwareRejected(()=>FirmwareWaveJobs.Create(queuePlan,cachePackagePin,queueHold,@"\\server.example.org\BIOS",queueNow,jobNow)),"held queue cannot export job");
Check(FirmwareRejected(()=>FirmwareWaveJobs.Create(queuePlan,cachePackagePin,queueInitial with{WaveForReview=2},@"\\server.example.org\BIOS",queueNow,jobNow)),"cannot skip pilot");
Check(FirmwareRejected(()=>FirmwareWaveJobs.Create(queuePlan,cachePackagePin,queueInitial,@"\\server.example.org\BIOS",queueNow,queueNow.AddMinutes(16))),"stale check blocks job");
Check(FirmwareRejected(()=>FirmwareWaveJobs.Validate(waveJob,jobNow.AddHours(25))),"expired job blocked");
var secondWaveJob=FirmwareWaveJobs.Create(queuePlan,cachePackagePin,queueNext,@"\\server.example.org\BIOS",queueNow,jobNow);
Check(secondWaveJob.Wave==2&&FirmwareWaveJobs.Select(secondWaveJob,QueueCurrent(queueNames[1]),jobNow).Status=="SelectedForStaging","second wave job only after verified pilot");
string jobPath=Path.Combine(Path.GetTempPath(),"LBM-job-"+Guid.NewGuid().ToString("N")+".json");
try
{
    string jobDigest=FirmwareWaveJobs.Export(jobPath,waveJob,jobNow);
    var loadedJob=FirmwareWaveJobs.Load(jobPath,jobDigest,jobNow);
    Check(loadedJob.Wave==waveJob.Wave&&loadedJob.Queue.Targets.SequenceEqual(waveJob.Queue.Targets),"pinned job round trip");
    Check(FirmwareRejected(()=>FirmwareWaveJobs.Load(jobPath,new string('D',64),jobNow)),"incorrect job digest rejected");
    bool overwriteBlocked=false;
    try{FirmwareWaveJobs.Export(jobPath,waveJob,jobNow);}catch(IOException){overwriteBlocked=true;}
    Check(overwriteBlocked,"job export never overwrites");
}
finally{if(File.Exists(jobPath))File.Delete(jobPath);}

using(var queueCancel=new CancellationTokenSource())
{
    queueCancel.Cancel();
    var cancelledQueue=await FirmwareQueue.CheckAsync(queuePlan,_=>throw new Exception("must not query"),queueNow,queueCancel.Token);
    Check(cancelledQueue.ExitCode==130&&cancelledQueue.Results.All(r=>r.Status=="NotStarted"),"queue cancellation preserves targets");
}
if(OperatingSystem.IsWindows()){
    string dir=Path.Combine(Path.GetTempPath(),"LenovoBIOSManager-tests-"+Guid.NewGuid());
    try{
        var f=new Fake(valid,choices);var r=new ChangeService(f).Apply(change,dir);
        Check(r.Status=="SavedPendingReboot"&&f.Calls.SequenceEqual(new[]{"stage","save"})&&File.Exists(r.BackupPath),"backup and stage/save order");
        f=new Fake(valid,choices){StageResult="System Busy"};r=new ChangeService(f).Apply(change,dir);
        Check(r.Status=="StageFailed"&&f.Calls.SequenceEqual(new[]{"stage"}),"no save on stage failure");
        f=new Fake(valid,choices){SaveResult="Access Denied"};r=new ChangeService(f).Apply(change,dir);
        Check(r.Status=="SaveFailed"&&f.Calls.Count==2,"no retry on save failure");
        f=new Fake(valid with{PasswordState=2},choices);r=new ChangeService(f).Apply(change,dir);
        Check(r.Status=="Blocked"&&f.Calls.Count==0,"blocked before write");
        f=new Fake(valid,choices){ThrowOnStage=true};r=new ChangeService(f).Apply(change,dir);
        Check(r.Status=="UnknownWriteState"&&f.Calls.Count==1,"ambiguous write failure");
        // A real backup failure: pass a file path as the directory.
        string file=Path.Combine(dir,"blocked");File.WriteAllText(file,"test");f=new Fake(valid,choices);
        try{new ChangeService(f).Apply(change,file);}catch(IOException){}
        Check(f.Calls.Count==0,"backup failure prevents writing");
        f=new Fake(batchInventory,choices);
        var batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="SavedPendingReboot"&&batchResult.StagedCount==2&&batchResult.SaveAcknowledged&&
            f.Calls.SequenceEqual(new[]{"stage","stage","save"})&&File.Exists(batchResult.BackupPath)&&File.Exists(batchResult.BackupPath+".result.json"),"batch stages all then saves once");
        f=new Fake(batchInventory,choices){FailStageNumber=2};
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="StageFailed"&&batchResult.StagedCount==1&&!batchResult.SaveAcknowledged&&
            f.Calls.SequenceEqual(new[]{"stage","stage"}),"second stage failure never saves");
        f=new Fake(batchInventory,choices){SaveResult="Access Denied"};
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="SaveFailed"&&f.Calls.SequenceEqual(new[]{"stage","stage","save"}),"batch save failure not retried");
        f=new Fake(batchInventory,["Disable"]);
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="Blocked"&&f.Calls.Count==0,"unsupported choice blocks entire batch");
        f=new Fake(batchInventory with{PasswordState=2},choices);
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="Blocked"&&f.Calls.Count==0,"protected batch blocked");
        f=new Fake(batchInventory,choices);
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,file);
        Check(batchResult.Status=="Blocked"&&f.Calls.Count==0,"batch backup failure prevents stage");
        f=new Fake(batchInventory,choices){ThrowOnStage=true};
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="UnknownWriteState"&&f.Calls.SequenceEqual(new[]{"stage"}),"batch exception stops");
        f=new Fake(batchInventory,choices){NextScan=batchInventory with{Settings=[batchInventory.Settings[0] with{Value="Changed"},batchInventory.Settings[1]]}};
        batchResult=new ProfileApplyService(f).Apply(batchProfile,batchPlan,dir);
        Check(batchResult.Status=="Blocked"&&f.Calls.Count==0,"changed inventory after backup blocks all writes");
        f=new Fake(protectedBatchInventory,choices);
        batchResult=new ProfileApplyService(f).Apply(batchProfile,protectedBatchPlan,dir);
        Check(batchResult.Status=="Blocked"&&f.Calls.Count==0,"password-free service rejects SVP plan");
        using(var protectedFixture=new AuthSettingFixture())
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices))
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="SavedPendingReboot"&&report.StagedCount==2&&report.SaveAcknowledged&&
                protectedFixture.Calls.SequenceEqual(new[]{"stage:WakeOnLAN,Enable","stage:AfterPowerLoss,Enable",
                    "auth:WmiOpcodePasswordAdmin:TestOnly1;","save:"}),"protected batch stages all then authenticates and saves once");
            Check(!File.ReadAllText(report.BackupPath!).Contains("TestOnly1")&&
                !File.ReadAllText(report.BackupPath+".result.json").Contains("TestOnly1"),"protected batch files exclude SVP");
        }
        var legacyBatch=protectedBatchInventory with{Classes=[..valid.Classes,"Lenovo_SetBiosPassword"]};
        using(var protectedFixture=new AuthSettingFixture())
        {
            var report=new ProfileApplyService(new Fake(legacyBatch,choices))
                .ApplyAuthenticated(batchProfile,SmartProfiles.Plan(batchProfile,legacyBatch,_=>choices,true),
                    legacyBatch,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="SavedPendingReboot"&&protectedFixture.Calls.SequenceEqual(new[]{
                "stage:WakeOnLAN,Enable,TestOnly1,ascii,us","stage:AfterPowerLoss,Enable,TestOnly1,ascii,us",
                "save:TestOnly1,ascii,us"}),"legacy batch includes SVP and saves once");
        }
        using(var protectedFixture=new AuthSettingFixture{FailStep=2})
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices))
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="StageFailed"&&report.StagedCount==1&&protectedFixture.Calls.Count==2&&!report.SaveAcknowledged,
                "protected batch stage failure stops before authentication and save");
        }
        using(var protectedFixture=new AuthSettingFixture{FailStep=3})
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices))
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="AuthenticationFailed"&&protectedFixture.Calls.Count==3&&!report.SaveAcknowledged&&
                !report.Message.Contains("TestOnly1"),"protected batch auth failure never saves");
        }
        using(var protectedFixture=new AuthSettingFixture{ThrowStep=4})
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices))
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="UnknownWriteState"&&protectedFixture.Calls.Count==4&&!report.Message.Contains("TestOnly1"),
                "protected batch exception redacted");
        }
        using(var protectedFixture=new AuthSettingFixture())
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices){NextScan=legacyBatch})
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",dir,_=>protectedFixture);
            Check(report.Status=="Blocked"&&protectedFixture.Calls.Count==0,"changed API blocked before stage");
        }
        using(var protectedFixture=new AuthSettingFixture())
        {
            var report=new ProfileApplyService(new Fake(protectedBatchInventory,choices))
                .ApplyAuthenticated(batchProfile,protectedBatchPlan,protectedBatchInventory,"TestOnly1",file,_=>protectedFixture);
            Check(report.Status=="Blocked"&&protectedFixture.Calls.Count==0,"protected batch backup failure blocks all stages");
        }
        using(var authFake=new AuthSettingFixture())
        {
            var resultAuth=new AuthenticatedSettingService(new Fake(authSettingInventory,choices),_=>authFake)
                .Apply(authSettingInventory,change,"TestOnly1",dir);
            Check(resultAuth.Status=="SavedPendingReboot"&&File.Exists(resultAuth.BackupPath)&&
                !File.ReadAllText(resultAuth.BackupPath!).Contains("TestOnly1")&&authFake.Calls.Count==3,"authenticated backup before stage excludes credential");
        }
        using(var authFake=new AuthSettingFixture())
        {
            var resultAuth=new AuthenticatedSettingService(new Fake(authSettingInventory,choices),_=>authFake)
                .Apply(authSettingInventory,change,"TestOnly1",file);
            Check(resultAuth.Status=="Blocked"&&authFake.Calls.Count==0,"authenticated backup failure prevents write");
        }
        using(var authFake=new AuthSettingFixture())
        {
            var resultAuth=new AuthenticatedSettingService(new Fake(authSettingInventory,choices){NextScan=authSettingInventory with{PasswordState=0}},_=>authFake)
                .Apply(authSettingInventory,change,"TestOnly1",dir);
            Check(resultAuth.Status=="Blocked"&&authFake.Calls.Count==0,"changed authentication state blocks write");
        }
    }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
}

var desktopRow=Codec.ParseSetting("WakeonLAN,Disabled;[Optional:Automatic,Disabled,Primary]")!;
var desktopOther=Codec.ParseSetting("AfterPowerLoss,Off[Optional:Off,On,Last State]")!;
var desktopInventory=new Inventory("LENOVO","12TY-TEST","M5GKT60A",2,
    ["Lenovo_BiosSetting","Lenovo_BiosPasswordSettings","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_WmiOpcodeInterface"],
    [desktopRow,desktopOther],[],DateTimeOffset.UtcNow){ProductName="ThinkCentre M70t Gen 5 (synthetic)",SystemFamily="ThinkCentre"};
var desktopChange=new Change("WakeonLAN","Disabled","Automatic");
var desktopOptions=DesktopOptions.Read(desktopRow);
Check(desktopOptions?.Current=="Disabled"&&desktopOptions.Values.SequenceEqual(new[]{"Automatic","Disabled","Primary"}),
    "desktop current value and embedded options");
Check(DesktopOptions.Read(desktopOther)?.Current=="Off","desktop inline Optional without semicolon");
Check(desktopRow.DisplayValue=="Disabled"&&desktopRow.Value.Contains("[Optional:")&&
    !System.Text.Json.JsonSerializer.Serialize(desktopRow,Codec.Json).Contains("DisplayValue"),"raw JSON remains unchanged");
foreach(string raw in new[]{"WakeonLAN,Disabled","WakeonLAN,Disabled;[Optional:Automatic,Disabled",
    "WakeonLAN,Disabled;[Optional:Automatic,Disabled]extra","WakeonLAN,Disabled;[Optional:Automatic,Disabled,disabled]",
    "WakeonLAN,Disabled;[Optional:Automatic,Primary]","WakeonLAN,Disabled;[Optional:Disabled,Automatic;Injected]",
    "WakeonLAN,Disabled;[Optional:Disabled, Automatic]","WakeonLAN,Disabled;[Optional:Disabled,Automatic][Optional:Disabled,Automatic]",
    "WakeonLAN,Disabled;[Optional:Disabled,Automatic];;","WakeonLAN,Disabled;[Optional:Disabled,Automatic\n]"})
    Check(DesktopOptions.Read(Codec.ParseSetting(raw)!) is null,"malformed or ambiguous desktop row rejected");
Check(DesktopOptions.Read(desktopRow with{Value="Disabled"}) is null,"inconsistent raw inventory rejected");
Check(DesktopSettingPolicy.Inspect(desktopInventory).Mode=="Opcode"&&DesktopSettingPolicy.Validate(desktopInventory,desktopChange) is null,
    "desktop SVP opcode candidate");
Check(DesktopSettingPolicy.Inspect(desktopInventory with{PasswordState=0}).Mode=="NoPassword","desktop unprotected candidate");
var remoteDesktopTime=DateTimeOffset.UtcNow;
var remoteDesktopSnapshot=new RemoteSettingSnapshot("desktop.example.invalid",new string('C',64),
    remoteDesktopTime.AddHours(-1),desktopInventory with{CapturedAt=remoteDesktopTime},desktopOptions!.Values);
Check(RemoteSettingEdit.CanReview(desktopInventory,desktopRow)&&RemoteSettingEdit.Current(desktopInventory,desktopRow)=="Disabled"&&
    RemoteSettingEdit.Reason(remoteDesktopSnapshot,desktopChange,remoteDesktopTime)==null,"remote desktop embedded choices are explicit");
Check(RemoteSettingEdit.Reason(remoteDesktopSnapshot with{Choices=["Disabled","Automatic"]},desktopChange,remoteDesktopTime)!=null,
    "remote desktop blocks incomplete embedded list");
Check(RemoteSettingEdit.Reason(remoteDesktopSnapshot with{Inventory=remoteDesktopSnapshot.Inventory with{PasswordState=130}},desktopChange,remoteDesktopTime)!=null,
    "remote desktop certificate protection blocked");
using(var remoteDesktopAuth=new RemoteEditAuthFixture())
{
    var outcome=RemoteSettingEdit.ApplyAuthenticated(remoteDesktopSnapshot,desktopChange,"TestOnly1",
        ()=>remoteDesktopSnapshot,(_,_)=>"fixture",remoteDesktopAuth,()=>remoteDesktopTime);
    Check(outcome.Status=="SavedPendingReboot"&&remoteDesktopAuth.Calls.SequenceEqual(new[]{"stage","auth","save"}),"remote desktop uses established opcode sequence");
}
var remoteDesktopFree=remoteDesktopSnapshot with{Inventory=remoteDesktopSnapshot.Inventory with{PasswordState=0}};
Check(RemoteSettingEdit.Apply(remoteDesktopFree,desktopChange,()=>remoteDesktopFree,(_,_)=>"fixture",
    _=>"Success",()=>"Success",()=>remoteDesktopTime).Status=="SavedPendingReboot","remote desktop password-free uses embedded choices");
Check(RemoteSettingEdit.Reason(remoteDesktopSnapshot with{Inventory=remoteDesktopSnapshot.Inventory with{Classes=[..desktopInventory.Classes,"Lenovo_GetBiosSelections"]}},
    desktopChange,remoteDesktopTime)!=null,"remote desktop cannot downgrade a reported selection API");

foreach(uint? mask in new uint?[]{null,1,3,4,64,66,128,130,256})
    Check(!DesktopSettingPolicy.Inspect(desktopInventory with{PasswordState=mask}).Eligible,"unsupported desktop protection rejected");
Check(!DesktopSettingPolicy.Inspect(desktopInventory with{Classes=desktopInventory.Classes.Where(c=>c!="Lenovo_WmiOpcodeInterface").ToArray()}).Eligible,"SVP without opcode blocked");
Check(!DesktopSettingPolicy.Inspect(desktopInventory with{ProductName="ThinkPad",SystemFamily="ThinkPad"}).Eligible,"ThinkPad excluded from desktop path");
Check(!DesktopSettingPolicy.Inspect(desktopInventory with{ProductName="ThinkStation",SystemFamily="ThinkCentre"}).Eligible,"ambiguous family blocked");
Check(!DesktopSettingPolicy.Inspect(desktopInventory with{Classes=[..desktopInventory.Classes,"Lenovo_GetBiosSelections"]}).Eligible,"no downgrade from selections API");
Check(DesktopSettingPolicy.Validate(desktopInventory with{Settings=[desktopRow,desktopRow with{Name="WakeOnLAN"}]},desktopChange)!=null,"duplicate case-insensitive name blocked");
Check(DesktopSettingPolicy.Validate(desktopInventory,desktopChange with{Expected="Primary"})!=null,"stale current value blocked");
Check(DesktopSettingPolicy.Validate(desktopInventory,desktopChange with{Desired="Disabled"})!=null,"desktop no-op blocked");
Check(DesktopSettingPolicy.Validate(desktopInventory,desktopChange with{Desired="Enable"})!=null,"unreported value blocked");
var desktopSecurityRow=Codec.ParseSetting("SecureBoot,Enabled;[Optional:Enabled,Disabled]")!;
var desktopNumLock=Codec.ParseSetting("BootUpNumLockStatus,On;[Optional:On,Off]")!;
Check(DesktopSettingPolicy.Validate(desktopInventory with{Settings=[desktopNumLock]},new("BootUpNumLockStatus","On","Off")) is null,
    "desktop embedded NumLock choices supported");
var desktopBadNumLock=Codec.ParseSetting("BootUpNumLockStatus,On;[Optional:On,Enable]")!;
Check(DesktopSettingPolicy.Validate(desktopInventory with{Settings=[desktopBadNumLock]},new("BootUpNumLockStatus","On","Enable"))!=null,
    "desktop embedded undocumented value cannot authorize write");
Check(!RemoteSettingEdit.CanReview(desktopInventory with{Settings=[desktopSecurityRow]},desktopSecurityRow),"remote desktop security changes remain blocked");
Check(DesktopSettingPolicy.Validate(desktopInventory with{Settings=[desktopSecurityRow]},new("SecureBoot","Enabled","Disabled"))!=null,"desktop security write blocked");
Check(ApplyAvailability.Reason(desktopInventory,desktopRow,"Automatic",desktopOptions!.Values,false,true,false,false)==null,
    "desktop Apply enabled without Read choices");
Check(ApplyAvailability.Reason(desktopInventory,desktopRow,null,desktopOptions.Values,false,true,false,false)!.Contains("Select a new value"),"desktop requires explicit new value");
Check(ApplyAvailability.Reason(desktopInventory,desktopRow,"Automatic",desktopOptions.Values,false,false,false,false)!.Contains("administrator"),"desktop requires elevation");
Check(AuthenticatedSettings.Validate(desktopInventory,desktopChange,desktopOptions.Values)!=null&&
    Policy.Validate(desktopInventory with{PasswordState=0},desktopChange,desktopOptions.Values)!=null,"original policies remain unchanged");
if(OperatingSystem.IsWindows())
{
    string desktopTemp=Path.Combine(Path.GetTempPath(),"LBM-Desktop-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(desktopTemp);
    try
    {
        const string secret="TestOnly1";
        var fake=new AuthSettingFixture();
        var result=new DesktopSettingService(new Fake(desktopInventory,[]),mode=>{
            Check(mode=="Opcode","desktop exact opcode session");return fake;})
            .Apply(desktopInventory,desktopChange,secret,desktopTemp);
        Check(result.Status=="SavedPendingReboot"&&fake.Calls.SequenceEqual(new[]{
            "stage:WakeonLAN,Automatic","auth:WmiOpcodePasswordAdmin:TestOnly1;","save:"}),"desktop stage clean value, authenticate, save");
        Check(File.Exists(result.BackupPath)&&File.ReadAllText(result.BackupPath!).Contains("[Optional:")&&
            !File.ReadAllText(result.BackupPath!).Contains(secret),"desktop raw backup excludes password");
        var unprotected=desktopInventory with{PasswordState=0};
        fake=new AuthSettingFixture();
        result=new DesktopSettingService(new Fake(unprotected,[]),mode=>{
            Check(mode=="NoPassword","desktop exact unprotected session");return fake;})
            .Apply(unprotected,desktopChange,"",desktopTemp);
        Check(result.Status=="SavedPendingReboot"&&fake.Calls.SequenceEqual(new[]{"stage:WakeonLAN,Automatic","save:"}),
            "unprotected desktop stage and save only");
        foreach(int step in new[]{1,2,3})
        {
            fake=new AuthSettingFixture{FailStep=step};
            result=new DesktopSettingService(new Fake(desktopInventory,[]),_=>fake)
                .Apply(desktopInventory,desktopChange,secret,desktopTemp);
            Check(result.Status==new[]{"StageFailed","AuthenticationFailed","SaveFailed"}[step-1]&&
                fake.Calls.Count==step&&!result.Message.Contains(secret),"desktop stops at failed stage/auth/save");
        }
        fake=new AuthSettingFixture{ThrowStep=2};
        result=new DesktopSettingService(new Fake(desktopInventory,[]),_=>fake)
            .Apply(desktopInventory,desktopChange,secret,desktopTemp);
        Check(result.Status=="UnknownWriteState"&&fake.Calls.Count==2&&!result.Message.Contains(secret),"desktop uncertain auth never saves or retries");
        var changedOptions=desktopInventory with{Settings=[Codec.ParseSetting("WakeonLAN,Disabled;[Optional:Automatic,Disabled]")!,desktopOther]};
        foreach(var changedInventory in new[]{changedOptions,desktopInventory with{BiosVersion="Changed"},
            desktopInventory with{PasswordState=0},desktopInventory with{Warnings=["Partial"]}})
        {
            fake=new AuthSettingFixture();
            result=new DesktopSettingService(new Fake(changedInventory,[]),_=>fake)
                .Apply(desktopInventory,desktopChange,secret,desktopTemp);
            Check(result.Status=="Blocked"&&fake.Calls.Count==0,"changed desktop inventory blocks before stage");
            fake=new AuthSettingFixture();
            result=new DesktopSettingService(new Fake(desktopInventory,[]){NextScan=changedInventory},_=>fake)
                .Apply(desktopInventory,desktopChange,secret,desktopTemp);
            Check(result.Status=="Blocked"&&fake.Calls.Count==0,"changed desktop inventory after backup blocks write");
        }
        string blockedPath=Path.Combine(desktopTemp,"NotDirectory");
        File.WriteAllText(blockedPath,"fixture");
        fake=new AuthSettingFixture();
        result=new DesktopSettingService(new Fake(desktopInventory,[]),_=>fake)
            .Apply(desktopInventory,desktopChange,secret,blockedPath);
        Check(result.Status=="Blocked"&&fake.Calls.Count==0,"desktop backup failure prevents mutation");
    }
    finally{Directory.Delete(desktopTemp,true);}
}


Check(FirmwareAuthentication.Normalize("Access Denied")=="Access Denied"&&
    FirmwareAuthentication.Normalize("Access Denied TestOnly1")=="Not acknowledged"&&
    FirmwareAuthentication.Normalize("Success")=="Success"&&FirmwareAuthentication.Normalize(0)=="Not acknowledged",
    "standard firmware statuses only; raw credential-bearing text suppressed");
using(var denied=new AuthSettingFixture{FailStep=2,Failure="Access Denied"})
{
    var result=AuthenticatedSettings.Execute(authSettingCapability,change,"TestOnly1",denied,"fixture.json");
    Check(result.Status=="AuthenticationFailed"&&result.AuthenticationRejected&&denied.Calls.Count==2&&
        !System.Text.Json.JsonSerializer.Serialize(result,Codec.Json).Contains("AuthenticationRejected"),
        "explicit auth rejection recognized in memory without changing result JSON or retrying");
}
using(var denied=new AuthSettingFixture{FailStep=1,Failure="Access Denied"})
{
    var result=AuthenticatedSettings.Execute(authLegacy,change,"TestOnly1",denied,"fixture.json");
    Check(result.Status=="StageFailed"&&result.AuthenticationRejected&&denied.Calls.Count==1,"legacy denied stage does not save");
}
using(var denied=new AuthSettingFixture{FailStep=3,Failure="Access Denied"})
{
    var result=AuthenticatedSettings.Execute(authSettingCapability,change,"TestOnly1",denied,"fixture.json");
    Check(result.Status=="SaveFailed"&&result.AuthenticationRejected&&denied.Calls.Count==3,"auth denied at save not retried");
}
var rejectedRotation=PasswordRotation.Execute(opcode,"OldTest1","NewTest2",_=>"Access Denied");
Check(rejectedRotation.AuthenticationRejected&&rejectedRotation.CompletedSteps==0&&
    !System.Text.Json.JsonSerializer.Serialize(rejectedRotation,Codec.Json).Contains("AuthenticationRejected"),
    "rotation refusal distinguished without serializing extra fields");


foreach(string input in new[]{"PC01","pc01.example.invalid","192.0.2.10","2001:db8::10","  PC01  "})
    Check(ManualRemoteTarget.ValidInput(input),"manual remote target syntax "+input);
foreach(string input in new[]{"","localhost","localhost.localhost","127.0.0.1","::1","0.0.0.0","::","255.255.255.255","224.0.0.1",
    "ff02::1","fe80::1","fe80::1%2","169.254.1.2","::ffff:192.0.2.10","192.000.2.10","192.0.2.0/24",
    "192.0.2.1-192.0.2.20","PC*",@"\\pc01\root\wmi","pc01,pc02","http://pc01","123","0x7f000001"})
    Check(!ManualRemoteTarget.ValidInput(input),"reject unsafe or ambiguous manual input "+input);
int manualReverseCalls=0,manualForwardCalls=0;
string? manualReverse(System.Net.IPAddress ip){manualReverseCalls++;return "PC01.Example.Invalid.";}
System.Net.IPAddress[] manualForward(string name){manualForwardCalls++;return [System.Net.IPAddress.Parse("192.0.2.10"),System.Net.IPAddress.Parse("2001:db8::10")];}
ManualTargetResolution ResolveManual(string input,string? hint=null,string? scope=null)=>
    ManualRemoteTarget.Resolve(input,hint,scope,manualReverse,manualForward);
Check(ResolveManual("PC01","example.invalid").Target=="pc01.example.invalid"&&manualReverseCalls==0&&manualForwardCalls==0,
    "qualify short name without DNS queries");
Check(ResolveManual("PC01","wrong.invalid","example.invalid").Target=="pc01.example.invalid","selected credential domain has priority");
Check(ResolveManual("PC01").Status=="Blocked","unknown short name suffix requires FQDN");
Check(ResolveManual("pc01.example.invalid").Target=="pc01.example.invalid"&&manualReverseCalls==0&&manualForwardCalls==0,
    "explicit FQDN unchanged without extra lookup");
Check(ResolveManual("pc01.child.example.invalid",null,"example.invalid").Status=="Blocked","no nested domain credential use");
Check(ResolveManual("192.0.2.10",null,"example.invalid").Target=="pc01.example.invalid"&&manualReverseCalls==1&&manualForwardCalls==1,
    "IPv4 requires matching reverse and forward DNS");
Check(ResolveManual("2001:db8::10",null,"example.invalid").Target=="pc01.example.invalid","IPv6 matching DNS");
Check(ResolveManual("192.0.2.11").Status=="IdentityMismatch","mismatched forward address rejected");
Check(ResolveManual("192.0.2.10",null,"other.invalid").Status=="Blocked","reverse name outside credential domain rejected");
Check(ManualRemoteTarget.Resolve("192.0.2.10",null,null,_=>null,_=>throw new Exception("must not forward")).Status=="Unavailable",
    "missing PTR does not query forward or WMI");
Check(ManualRemoteTarget.Resolve("192.0.2.10",null,null,_=>"pc01",_=>throw new Exception("must not forward")).Status=="Unavailable",
    "invalid PTR does not query forward");
var manualDnsError=ManualRemoteTarget.Resolve("192.0.2.10",null,null,_=>throw new IOException("PrivateFixture"),manualForward);
Check(manualDnsError.Status=="Unavailable"&&!manualDnsError.Message.Contains("PrivateFixture"),"DNS exceptions redacted");


Check(DirectoryInventoryPolicy.RosterFilter("")=="(objectCategory=computer)"&&
    DirectoryInventoryPolicy.RosterFilter("PC-01")==DirectoryInventoryPolicy.ComputerFilter("PC-01"),
    "GUI roster permits blank prefix without changing fixed LDAP filter");
Check(FirmwareRejected(()=>DirectoryInventoryPolicy.RosterFilter("*")),"roster filter injection rejected");
Check(DirectoryInventoryPolicy.MaxComputers==200&&DirectoryInventoryPolicy.MaxRosterComputers==100000&&
    DirectoryInventoryPolicy.RosterViewPageSize==50,"separate bounded roster and batch limits");
var rosterFixture=new DirectoryComputer("CLIENT01","client01.example.invalid","CN=CLIENT01,OU=Classroom,DC=example,DC=invalid","Windows 11",true);
Check(DirectoryAccess.InitialState(rosterFixture,"example.invalid")=="Not checked"&&
    DirectoryAccess.InitialState(rosterFixture with{Enabled=false},"example.invalid")=="Disabled"&&
    DirectoryAccess.InitialState(rosterFixture with{Enabled=null},"example.invalid")=="Not eligible"&&
    DirectoryAccess.InitialState(rosterFixture with{DnsHostName="client01.child.example.invalid"},"example.invalid")=="Not eligible",
    "AD account eligibility distinct from availability");
Check(DirectoryAccess.Matches(rosterFixture,"Online","classroom","Windows 11","Enabled","Online")&&
    !DirectoryAccess.Matches(rosterFixture,"No access","classroom","Windows 11","Enabled","Online")&&
    !DirectoryAccess.Matches(rosterFixture,"Online","classroom","Windows 10","Enabled","Online")&&
    !DirectoryAccess.Matches(rosterFixture,"Online","classroom","Windows 11","Disabled","Online")&&
    !DirectoryAccess.Matches(rosterFixture,"Online","absent","All OS","All accounts","All statuses"),
    "roster filters combine OU text, OS, account and observed access");
Check(DirectoryAccess.ClassifyFailure(unchecked((int)0x80070005),false)=="No access"&&
    DirectoryAccess.ClassifyFailure(unchecked((int)0x80041003),true)=="No access"&&
    DirectoryAccess.ClassifyFailure(unchecked((int)0x800706BA),false)=="No response"&&
    DirectoryAccess.ClassifyFailure(unchecked((int)0x800706BA),true)=="WMI unavailable"&&
    DirectoryAccess.ClassifyFailure(unchecked((int)0x80090322),false)=="Authentication issue"&&
    DirectoryAccess.ClassifyFailure(unchecked((int)0x80004005),false)=="Unknown",
    "WMI refusal, no response, authentication and unknown classified separately");
var rosterTargets=Enumerable.Range(1,50).Select(i=>$"client{i:00}.example.invalid").ToArray();
var observations=new System.Collections.Concurrent.ConcurrentBag<DirectoryAccessObservation>();
int activeRosterChecks=0,peakRosterChecks=0;
await DirectoryAccess.CheckPageAsync(rosterTargets,target=>{
    int active=Interlocked.Increment(ref activeRosterChecks);
    int old;
    while(active>(old=Volatile.Read(ref peakRosterChecks))&&Interlocked.CompareExchange(ref peakRosterChecks,active,old)!=old){}
    try
    {
        if(target==rosterTargets[0])return new("wrong.example.invalid","Online","synthetic",DateTimeOffset.UtcNow);
        if(target==rosterTargets[1])throw new IOException("fixture private details");
        return new(target,"Online","synthetic",DateTimeOffset.UtcNow);
    }
    finally{Interlocked.Decrement(ref activeRosterChecks);}
},observations.Add);
Check(observations.Count==50&&observations.Count(o=>o.State=="Unknown")==2&&
    observations.Select(o=>o.Target).Distinct().Count()==50&&peakRosterChecks<=DirectoryAccess.MaxParallelism&&DirectoryAccess.MaxParallelism==7,
    "bounded page workers retain all results and reject mismatched observations");
bool oversizeRoster=false;
try{await DirectoryAccess.CheckPageAsync([..rosterTargets,"extra.example.invalid"],_=>throw new Exception("must not run"),_=>{});}
catch(ArgumentException){oversizeRoster=true;}
Check(oversizeRoster,"status check cannot exceed one page");
using(var rosterCancellation=new CancellationTokenSource())
{
    rosterCancellation.Cancel();int calls=0;
    await DirectoryAccess.CheckPageAsync(rosterTargets,_=>{Interlocked.Increment(ref calls);throw new Exception();},_=>{},rosterCancellation.Token);
    Check(calls==0,"cancelled page does not start any WMI observation");
}


var diagNow=DateTimeOffset.UtcNow;
var diagStart=new RemoteDiagnostic(diagNow){Target=RemoteCheck.Confirmed};
var diagDenied=diagStart.Failed(RemoteLayer.WindowsWmi,@"root\cimv2: connect",unchecked((int)0x80070005));
Check(diagDenied.WindowsWmi==RemoteCheck.Denied&&diagDenied.Identity==RemoteCheck.NotTested&&
    diagDenied.BiosSettings==RemoteCheck.NotTested&&diagDenied.Recommendation.Contains("DCOM remote access"),
    "diagnostic distinguishes connection denial from untested identity and settings");
var diagNamespace=diagStart with{WindowsWmi=RemoteCheck.Confirmed,Identity=RemoteCheck.Confirmed,
    Manufacturer=RemoteMaker.Lenovo,LenovoNamespace=RemoteCheck.Confirmed};
Check(diagNamespace.BiosLabel=="Not tested"&&diagNamespace.Recommendation.Contains("Read BIOS"),
    "namespace success alone does not establish BIOS read access");
var diagMeta=diagNamespace.Failed(RemoteLayer.Metadata,@"root\wmi: discover classes",unchecked((int)0x80041010));
var diagSettings=diagMeta.Failed(RemoteLayer.BiosSettings,@"root\wmi: query Lenovo_BiosSetting",unchecked((int)0x80041003));
Check(diagSettings.WindowsWmi==RemoteCheck.Confirmed&&diagSettings.LenovoNamespace==RemoteCheck.Confirmed&&
    diagSettings.BiosLabel=="Access denied"&&diagSettings.FailureLayer==RemoteLayer.BiosSettings&&
    diagSettings.Recommendation.Contains("Remote Enable"),"settings refusal after namespace success takes priority over metadata issue");
var diagReadable=diagNamespace with{BiosSettings=RemoteCheck.Confirmed};
Check(diagReadable.BiosLabel=="Readable"&&diagReadable.Detail.Contains("Network reachability was not tested independently")&&
    diagReadable.Recommendation.Contains("This read did not change settings")&&
    diagReadable.Recommendation.Contains("only for eligible settings"),"readable settings do not claim network or write approval");
var diagMismatch=diagStart with{WindowsWmi=RemoteCheck.Confirmed,Identity=RemoteCheck.Mismatch};
Check(diagMismatch.Manufacturer==RemoteMaker.NotTested&&diagMismatch.Recommendation.Contains("actual Windows hostname"),"mismatched identity does not infer vendor");
var diagBlocked=new RemoteDiagnostic(diagNow){Target=RemoteCheck.Blocked};
Check(diagBlocked.WindowsWmi==RemoteCheck.NotTested&&diagBlocked.Recommendation.Contains("No WMI connection was attempted"),"invalid target stays untested");
var diagReport=new RemoteInventoryReport("Unavailable","Fixture","pc01.example.invalid"){Diagnostic=diagDenied};
var diagObservation=new DirectoryAccessObservation("pc01.example.invalid","No access","Fixture",diagNow){Diagnostic=diagDenied};
Check(!System.Text.Json.JsonSerializer.Serialize(diagReport,Codec.Json).Contains("Diagnostic")&&
    !System.Text.Json.JsonSerializer.Serialize(diagObservation,Codec.Json).Contains("Diagnostic"),"live diagnostic evidence does not change serialized legacy report schemas");

if(OperatingSystem.IsWindows())BiosSimulatorTests.Run(Check);
DirectoryRefreshFixture.Test(Check);
EnterpriseInventoryFixture.Test(Check).GetAwaiter().GetResult();
Console.WriteLine($"{tests} tests passed (simulated provider; no actual BIOS access).");
sealed class Fake(Inventory inventory,string[] choices):IBiosProvider
{
    public List<string> Calls {get;}=[];
    public string StageResult {get;init;}="Success";
    public string SaveResult {get;init;}="Success";
    public bool ThrowOnStage {get;init;}
    public int FailStageNumber {get;init;}
    public Inventory? NextScan {get;init;}
    private int scans;
    public Inventory Scan()=>++scans>1&&NextScan is not null?NextScan:inventory;
    public string[] Selections(string name)=>choices;
    public string Stage(string name,string value){Calls.Add("stage");if(ThrowOnStage)throw new IOException();return FailStageNumber>0&&Calls.Count==FailStageNumber?"System Busy":StageResult;}
    public string Save(){Calls.Add("save");return SaveResult;}
}

sealed class AppHttpSequence(HttpResponseMessage[] responses):HttpMessageHandler
{
    public List<Uri> Requests{get;}=[];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(request.Headers.Authorization is not null||request.Headers.Contains("Cookie"))throw new InvalidOperationException("Credentials on asset request.");
        if(Requests.Count>=responses.Length)throw new InvalidOperationException("Unexpected extra HTTP request.");
        var response=responses[Requests.Count];Requests.Add(request.RequestUri!);response.RequestMessage=request;
        return Task.FromResult(response);
    }
}
sealed class HttpFixture(HttpResponseMessage response):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        response.RequestMessage=request;
        return Task.FromResult(response);
    }
}

sealed class AuthSettingFixture:IAuthenticatedSettingSession
{
    public List<string> Calls {get;}=[];
    public int FailStep{get;init;}
    public string Failure{get;init;}="Access Denied TestOnly1";
    public int ThrowStep{get;init;}
    private string Call(string value)
    {
        Calls.Add(value);
        if(Calls.Count==ThrowStep)throw new IOException("TestOnly1");
        return Calls.Count==FailStep?Failure:"Success";
    }
    public string Stage(string parameter)=>Call("stage:"+parameter);
    public string Authenticate(string parameter)=>Call("auth:"+parameter);
    public string Save(string? parameter)=>Call("save:"+parameter);
    public void Dispose(){}
}

sealed class PilotFixture(Inventory inventory,string[] choices):IBiosProvider
{
    public List<string> Calls {get;}=[];
    public bool ThrowScan {get;init;}
    public bool ThrowChoice {get;init;}
    public Inventory Scan(){Calls.Add("scan");if(ThrowScan)throw new IOException("PrivateFixture");return inventory;}
    public string[] Selections(string name){Calls.Add(name);if(ThrowChoice)throw new IOException("PrivateFixture");return choices;}
    public string Stage(string name,string value)=>throw new InvalidOperationException("Pilot must not stage.");
    public string Save()=>throw new InvalidOperationException("Pilot must not save.");
}
