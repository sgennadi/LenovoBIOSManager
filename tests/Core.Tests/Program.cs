using LenovoBiosManager.Core;

var valid = new Inventory("LENOVO","Test model","TEST",0,["Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_GetBiosSelections"],[new("WakeOnLAN","Disable","WakeOnLAN,Disable")],[],DateTimeOffset.UtcNow);
var change = new Change("WakeOnLAN","Disable","Enable");
string[] choices = ["Enable","Disable"];
int tests = 0;
void Check(bool condition,string label){if(!condition)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);tests++;}
Check(Codec.ParseSetting("BootOrder,USB:HDD,other")?.Value=="USB:HDD,other","preserve comma-containing values");
Check(Codec.ParseSetting("invalid")==null,"reject malformed row");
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
    }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
}
Console.WriteLine($"{tests} tests passed (simulated provider; no actual BIOS access).");
sealed class Fake(Inventory inventory,string[] choices):IBiosProvider
{
    public List<string> Calls {get;}=[];
    public string StageResult {get;init;}="Success";
    public string SaveResult {get;init;}="Success";
    public bool ThrowOnStage {get;init;}
    public Inventory Scan()=>inventory;
    public string[] Selections(string name)=>choices;
    public string Stage(string name,string value){Calls.Add("stage");if(ThrowOnStage)throw new IOException();return StageResult;}
    public string Save(){Calls.Add("save");return SaveResult;}
}
