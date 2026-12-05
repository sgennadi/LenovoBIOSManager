using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record OneTimeWimResult(string Status,string Message,Guid? LoaderId=null,
    Guid? RamdiskId=null,string? JournalDirectory=null);

public static class OneTimeBcd
{
    private const string MutexName=@"Global\LenovoBiosManager_BootNext_Write";
    public static WimPendingStatus Status()=>ReadStatus(null);
    internal static WimPendingStatus ReadStatus(string? store)
    {
        var state=Read(store);
        var identity=state.Known&&state.BootSequence.Length==1?
            BcdBootStateReader.ReadIdentity(store,state.BootSequence[0]):null;
        return OneTimeBcdPolicy.Describe(state,identity);
    }

    public static OneTimeWimResult Schedule(string folder)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.");
        return WithLock(()=>ScheduleCore(folder));
    }
    private static OneTimeWimResult ScheduleCore(string folder)
    {
        Guid loader=Guid.NewGuid(),ram=Guid.NewGuid();
        string? journal=null;
        bool mutationAttempted=false;
        try
        {
            folder=Path.GetFullPath(folder);
            // User-controlled documents folders and permissive staging trees are
            // rejected for live boot. No secret storage or ACL changes are attempted.
            BootPathTrust.RequireTrusted(folder,"boot.wim","boot.sdi","manifest.json","Offline.bcd");
            var readiness=WimPreflight.Inspect(folder);
            if(!readiness.PreliminaryReady)return new("Blocked",string.Join(" | ",
                readiness.Checks.Where(c=>!c.Passed).Select(c=>$"{c.Name}: {c.Detail}")));
            string wim=Path.Combine(folder,"boot.wim"),sdi=Path.Combine(folder,"boot.sdi");
            var commands=WimBcdPlan.BuildOneTimeObjects(wim,sdi,loader,ram);
            // Deny ordinary file writes while we create and verify the BCD objects.
            using var imageLock=File.OpenRead(wim);
            using var sdiLock=File.OpenRead(sdi);
            using var manifestLock=File.OpenRead(Path.Combine(folder,"manifest.json"));
            var manifest=JsonSerializer.Deserialize<PreparedWimManifest>(manifestLock,Codec.Json)
                ??throw new InvalidDataException("Missing manifest.");
            if(!WimReadiness.ValidManifest(manifest)||
                !Convert.ToHexString(SHA256.HashData(imageLock)).Equals(manifest.WimSha256,StringComparison.OrdinalIgnoreCase)||
                !Convert.ToHexString(SHA256.HashData(sdiLock)).Equals(manifest.SdiSha256,StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Prepared files changed.");
            var before=BcdBootStateReader.ReadSystem();
            string? reason=OneTimeBcdPolicy.CanSchedule(before,loader);
            if(reason is not null)return new("Blocked",reason);
            var firmware=FirmwareBootReader.Read();
            reason=WimReadiness.FirmwareBlockReason(firmware);
            if(reason is not null)return new("Blocked",reason);
            journal=Path.Combine(folder,"LiveBoot-"+loader.ToString("N"));
            Directory.CreateDirectory(journal);
            string log=Path.Combine(journal,"BcdOperations.log");
            string backup=Path.Combine(journal,"SystemBCD.backup");
            Run(null,log,"/export",backup);
            if(!File.Exists(backup)||new FileInfo(backup).Length==0)throw new IOException("BCD backup missing.");
            using(var stream=new FileStream(Path.Combine(journal,"Operation.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,new{Schema=2,CreatedUtc=DateTimeOffset.UtcNow,
                    LoaderId=loader,RamdiskId=ram,Before=before,Directory=folder,
                    Note="Intent written before live BCD mutation. Verify actual state; do not import backup automatically."},Codec.Json);
                stream.Flush(true);
            }
            var all=Run(null,log,"/enum","all","/v");
            if(all.Contains(loader.ToString("B"),StringComparison.OrdinalIgnoreCase)||
                all.Contains(ram.ToString("B"),StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Unexpected GUID collision.",loader,ram,journal);
            var recheck=BcdBootStateReader.ReadSystem();
            if(!OneTimeBcdPolicy.SamePermanentState(before,recheck)||OneTimeBcdPolicy.CanSchedule(recheck,loader) is not null)
                return new("Blocked","Boot manager changed during preparation.",loader,ram,journal);
            mutationAttempted=true;
            foreach(var command in commands)Run(null,log,command);
            VerifyObjects(null,log,loader,ram,wim,sdi);
            var ready=BcdBootStateReader.ReadSystem();
            if(!OneTimeBcdPolicy.SamePermanentState(before,ready)||OneTimeBcdPolicy.CanSchedule(ready,loader) is not null||
                WimReadiness.FirmwareBlockReason(FirmwareBootReader.Read()) is not null)
                throw new IOException("Another boot task appeared or permanent configuration changed. No sequence was assigned.");
            BootPathTrust.RequireTrusted(folder,"boot.wim","boot.sdi","manifest.json");
            SetSequence(null,log,before,loader);
            return new("Scheduled","One-time Windows BootSequence verified. Permanent default and display order unchanged. Restart manually. Boot success is not established.",loader,ram,journal);
        }
        catch(Exception ex)
        {
            return new(mutationAttempted?"UnknownWriteState":"Blocked",
                $"{ex.GetType().Name}: {ex.Message}. Inspect BCD before retrying. Partial application entries may remain.",
                loader,ram,journal);
        }
    }

    public static OneTimeWimResult Cancel(Guid loader)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required.");
        return WithLock(()=>
        {
            bool attempted=false;
            string? journal=null;
            try
            {
                var before=BcdBootStateReader.ReadSystem();
                if(!before.Known||!before.BootSequence.SequenceEqual(new[]{loader}))
                    return new("Blocked","The expected GUID is not the sole pending sequence.");
                journal=Path.Combine(WmiProvider.BackupDirectory,"WimCancel-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(journal);
                string log=Path.Combine(journal,"BcdOperations.log");
                _=Run(null,log,"/enum",loader.ToString("B"),"/v");
                string? reason=OneTimeBcdPolicy.CanCancel(before,loader,BcdBootStateReader.ReadIdentity(null,loader).ApplicationMarker);
                if(reason is not null)return new("Blocked",reason,loader,null,journal);
                string backup=Path.Combine(journal,"SystemBCD.backup");
                Run(null,log,"/export",backup);
                if(!File.Exists(backup)||new FileInfo(backup).Length==0)throw new IOException("BCD backup missing.");
                var fresh=BcdBootStateReader.ReadSystem();
                if(!OneTimeBcdPolicy.SamePermanentState(before,fresh)||OneTimeBcdPolicy.CanCancel(fresh,loader,
                    BcdBootStateReader.ReadIdentity(null,loader).ApplicationMarker) is not null)
                    return new("Blocked","Pending sequence or entry changed.",loader,null,journal);
                attempted=true;
                RemoveSequence(null,log,before,loader);
                return new("Cancelled","One-time sequence removed and verified. The application loader, RAM disk object and image files are retained for manual review.",loader,null,journal);
            }
            catch(Exception ex){return new(attempted?"UnknownWriteState":"Blocked",$"{ex.Message}. Inspect BCD before retrying.",loader,null,journal);}
        });
    }

    // Shared with the native integration harness. Every command in that harness
    // is scoped to an explicit disposable store. No live import or delete.
    internal static void ExerciseOffline(string store,string log,string wim,string sdi,Guid loader,Guid ram)
    {
        if(string.IsNullOrWhiteSpace(store)||!File.Exists(store))throw new ArgumentException("Existing disposable offline store required.");
        var before=BcdBootStateReader.Read(store);
        string? reason=OneTimeBcdPolicy.CanSchedule(before,loader);
        if(reason is not null)throw new InvalidOperationException(reason+": "+string.Join("; ",before.Warnings));
        foreach(var command in WimBcdPlan.BuildOneTimeObjects(wim,sdi,loader,ram))Run(store,log,command);
        VerifyObjects(store,log,loader,ram,wim,sdi);
        SetSequence(store,log,before,loader);
        var pending=ReadStatus(store);
        if(!pending.CanCancel||pending.Status!="ApplicationPending"||!pending.BootSequence.SequenceEqual(new[]{loader}))
            throw new IOException("Offline status did not recognize exact application identity.");
        RemoveSequence(store,log,before,loader);
        if(ReadStatus(store).Status!="Idle")throw new IOException("Offline status did not return to idle.");
    }
    private static BcdBootState Read(string? store)=>store is null?BcdBootStateReader.ReadSystem():BcdBootStateReader.Read(store);
    private static bool HasMarker(string text,Guid loader)=>
        text.Contains(WimBcdPlan.OneTimeDescription(loader),StringComparison.Ordinal)&&
        text.Contains(@"\Windows\System32\winload.efi",StringComparison.OrdinalIgnoreCase);
    private static void VerifyObjects(string? store,string log,Guid loader,Guid ram,string wim,string sdi)
    {
        string l=Run(store,log,"/enum",loader.ToString("B"),"/v");
        string r=Run(store,log,"/enum",ram.ToString("B"),"/v");
        if(!BcdBootStateReader.ReadIdentity(store,loader).ApplicationMarker||!HasMarker(l,loader)||!l.Contains(ram.ToString("B"),StringComparison.OrdinalIgnoreCase)||
            !l.Contains(wim[2..],StringComparison.OrdinalIgnoreCase)||!r.Contains(sdi[2..],StringComparison.OrdinalIgnoreCase))
            throw new IOException("Created BCD objects do not report expected marker, IDs and paths.");
    }
    private static void SetSequence(string? store,string log,BcdBootState before,Guid loader)
    {
        var current=Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,current)||OneTimeBcdPolicy.CanSchedule(current,loader) is not null)
            throw new IOException("Boot manager state changed.");
        Run(store,log,"/bootsequence",loader.ToString("B"));
        var after=Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,after)||!after.BootSequence.SequenceEqual(new[]{loader}))
            throw new IOException("BootSequence or permanent menu readback mismatch.");
    }
    private static void RemoveSequence(string? store,string log,BcdBootState before,Guid loader)
    {
        var current=Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,current)||
            OneTimeBcdPolicy.CanCancel(current,loader,BcdBootStateReader.ReadIdentity(store,loader).ApplicationMarker) is not null)
            throw new IOException("Boot sequence cannot be safely cancelled.");
        Run(store,log,"/bootsequence",loader.ToString("B"),"/remove");
        var after=Read(store);
        if(!OneTimeBcdPolicy.SamePermanentState(before,after)||after.BootSequence.Length!=0)
            throw new IOException("Cancellation or permanent menu readback mismatch.");
    }
    internal static OneTimeWimResult WithLock(Func<OneTimeWimResult> action)
    {
        try
        {
            using var mutex=new Mutex(false,MutexName);
            bool owned=false;
            try
            {
                try{owned=mutex.WaitOne(TimeSpan.Zero);}
                catch(AbandonedMutexException){owned=true;return new("Blocked","A previous boot operation was interrupted. Inspect firmware and BCD first.");}
                return owned?action():new("Blocked","Another boot operation is running.");
            }
            finally{if(owned)mutex.ReleaseMutex();}
        }
        catch(Exception ex){return new("Blocked",ex.Message);}
    }
    internal static string Run(string? store,string log,params string[] arguments)
    {
        if(arguments.Length==0||arguments[0] is not ("/create" or "/set" or "/enum" or "/bootsequence" or "/export" or "/delete"))
            throw new InvalidOperationException("Unexpected BCD command.");
        if(arguments[0]=="/delete"&&(arguments.Length!=3||
            !Guid.TryParseExact(arguments[1],"B",out var deleteId)||deleteId==Guid.Empty||arguments[2]!="/nocleanup"))
            throw new InvalidOperationException("Only a verified exact object deletion without reference cleanup is supported.");
        if(store is not null&&arguments[0]=="/export")throw new InvalidOperationException("No live export in offline test.");
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"bcdedit.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        if(store is not null){start.ArgumentList.Add("/store");start.ArgumentList.Add(store);}
        foreach(var value in arguments)start.ArgumentList.Add(value);
        File.AppendAllText(log,$"\n> {(store is null?"SYSTEM":"OFFLINE")} {string.Join(" ",arguments)}\n");
        using var process=Process.Start(start)??throw new IOException("Could not start BCDEdit.");
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(60000))
        {
            try{process.Kill(true);}catch{}
            throw new TimeoutException("BCDEdit timed out; result unknown.");
        }
        string output=stdout.GetAwaiter().GetResult(),errors=stderr.GetAwaiter().GetResult();
        File.AppendAllText(log,$"{output}\n{errors}\nExit: {process.ExitCode}\n");
        if(process.ExitCode!=0)throw new IOException($"BCDEdit exited with {process.ExitCode}; see {log}.");
        return output;
    }
}
