using System.Text.Json;
using LenovoBiosManager.Core;

// Synthetic time, process outcomes and boot observations; no native API,
// external process, network, real firmware journal or automatic restart.
internal sealed class FirmwareUpdateSimulator(
    string journalDirectory,FirmwareWaveJob job,FirmwareSilentPlan plan,
    FirmwareCatalogReport catalog,FirmwareCandidate candidate,FleetFirmwareDevice local,
    string pin,DateTimeOffset now)
{
    internal enum Outcome { ReservationOnly, Running, Exit0, Exit1, Exit5, LostResponse }
    private FirmwareBootObservation current=local.Boot!;
    private FirmwareVerificationIntent? intent;
    private int? exit;
    private int launches;
    private DateTimeOffset clock=now;
    internal int LaunchCount=>launches;
    internal string ReservationPath=>Path.Combine(journalDirectory,
        FirmwareWaveExecution.AttemptName(local.Boot!.DeviceHash,plan.PackageSha256));
    internal FleetFirmwareDevice Device=>local with{BiosVersion=current.BiosVersion,Boot=current};
    internal DateTimeOffset Now=>clock;

    internal string Begin(Outcome outcome)
    {
        // Use the production guard and exact device/package reservation name.
        // This test-only journal deliberately cannot authorize a real launch.
        if(File.Exists(ReservationPath))return "PreviousAttempt";
        if(FirmwareWaveExecution.BlockReason(job,Device,current,plan,catalog,candidate,clock) is not null)
            return "Blocked";
        var reservation=new FirmwareWaveAttempt(1,clock,local.Target,job.Wave,pin,pin,
            plan.PackageSha256,current,@"C:\SyntheticPackage");
        using(var file=new FileStream(ReservationPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(file,reservation,Codec.Json);file.Flush(true);}
        if(outcome==Outcome.ReservationOnly)return "ReviewRequired";
        clock=clock.AddSeconds(2);
        current=current with{ObservedUtc=clock};
        intent=new(2,"Silent",clock,pin,plan,current);
        launches++;
        if(outcome==Outcome.Running)return "Running";
        if(outcome==Outcome.LostResponse)return "UnknownLaunchState";
        exit=outcome switch{Outcome.Exit0=>0,Outcome.Exit1=>1,_=>5};
        return FirmwareSilentPolicy.Interpret(FirmwareSilentPolicy.Command(plan.Adapter),exit.Value).Status;
    }

    internal void Advance(TimeSpan elapsed)
    {
        clock+=elapsed;current=current with{ObservedUtc=clock};
    }

    internal void Reboot(string version)
    {
        clock=clock.AddMinutes(2);
        current=current with{BiosVersion=version,LastBootUtc=clock,ObservedUtc=clock};
    }

    internal FirmwareWaveResultReport Observe()
    {
        FirmwareWaveResultReport Report(string status,int code,string message,FirmwareVerificationReport? verification=null)=>
            new(status,message,code,clock,local.Target,job.Wave,pin,plan.PackageSha256,pin,verification);
        if(!File.Exists(ReservationPath))return Report("NoAttempt",3,"No synthetic reservation.");
        FirmwareWaveAttempt? reservation;
        try
        {
            using var stream=File.OpenRead(ReservationPath);
            reservation=JsonSerializer.Deserialize<FirmwareWaveAttempt>(stream,Codec.Json);
        }
        catch(JsonException){return Report("ReviewRequired",3,"Incomplete synthetic reservation.");}
        string? reason=FirmwareWaveResultPolicy.ReservationBlockReason(reservation,Device,pin,plan.PackageSha256,pin,clock);
        if(reason is not null)return Report("ReviewRequired",3,reason);
        if(intent is null)return Report("ReviewRequired",3,"Missing synthetic launch evidence.");
        reason=FirmwareWaveResultPolicy.LaunchBlockReason(reservation!,plan,intent,current);
        if(reason is not null)return Report("ReviewRequired",3,reason);
        var v=FirmwareVerification.Evaluate(plan,pin,intent,current,exit);
        return Report(v.Status=="Blocked"?"ReviewRequired":v.Status,v.Status=="Blocked"?3:v.ExitCode,v.Message,v);
    }

    internal void ChangeIdentity()
    {
        current=current with{DeviceHash=new string('9',64)};
    }
}

internal static class FirmwareUpdateSimulatorTests
{
    internal static async Task RunAsync(Action<bool,string> check,FirmwareWaveJob job,FirmwareSilentPlan plan,
        FirmwareCatalogReport catalog,FirmwareCandidate candidate,FleetFirmwareDevice local,string pin,DateTimeOffset now)
    {
        string root=Path.Combine(Path.GetTempPath(),"LBM-flash-sim-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        FirmwareUpdateSimulator New(string name,FirmwareSilentPlan? manifest=null,FleetFirmwareDevice? device=null)
        {
            string journal=Path.Combine(root,name);Directory.CreateDirectory(journal);
            return new(journal,job,manifest??plan,catalog,candidate,device??local,pin,now);
        }
        try
        {
            var success=New("success");
            check(success.Observe().Status=="NoAttempt","simulated device without attempt");
            check(success.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="VendorExitReview"&&success.LaunchCount==1,
                "desktop zero exit is review, not flash success");
            var waiting=success.Observe();
            check(waiting.Status=="AwaitingRestartOrReview"&&waiting.ExitCode==3&&waiting.Verification?.VendorExitCode==0,
                "vendor exit without later boot remains waiting");
            check(success.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="PreviousAttempt"&&success.LaunchCount==1,
                "same exact package reserved once, no retry");
            byte[] reservation=File.ReadAllBytes(success.ReservationPath);
            success.Reboot(plan.TargetVersion);
            var observed=success.Observe();
            check(observed.Status=="TargetVersionObserved"&&observed.ExitCode==0&&observed.Verification?.CurrentBios==plan.TargetVersion,
                "target version observed only after later boot");
            check(File.ReadAllBytes(success.ReservationPath).SequenceEqual(reservation)&&success.LaunchCount==1,
                "read-only result collection does not change reservation");
            var source=New("source");
            source.Begin(FirmwareUpdateSimulator.Outcome.Exit5);source.Reboot(plan.InstalledBios);
            check(source.Observe().Status=="SourceVersionStillPresent"&&source.Observe().ExitCode==4,
                "nonzero exit and source BIOS after restart require review");
            check(source.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="PreviousAttempt"&&source.LaunchCount==1,
                "failed update not replayed");
            var other=New("other");
            other.Begin(FirmwareUpdateSimulator.Outcome.Exit0);other.Reboot("SIM-OTHER");
            check(other.Observe().Status=="TargetVersionNotObserved","unexpected BIOS revision not counted as success");
            var unknown=New("unknown");
            check(unknown.Begin(FirmwareUpdateSimulator.Outcome.LostResponse)=="UnknownLaunchState","lost installer response simulated");
            check(unknown.Observe().Status=="AwaitingRestartOrReview"&&unknown.Observe().Verification?.VendorExitCode is null,
                "missing exit code does not establish failure or success");
            unknown.Reboot(plan.TargetVersion);
            check(unknown.Observe().Status=="TargetVersionObserved"&&unknown.Observe().Verification?.VendorExitCode is null,
                "later observation is independent of vendor exit, no causality claimed");
            var running=New("running");
            check(running.Begin(FirmwareUpdateSimulator.Outcome.Running)=="Running","unfinished installer modeled");
            running.Advance(TimeSpan.FromHours(2));
            check(running.Observe().Status=="AwaitingRestartOrReview"&&running.LaunchCount==1,
                "long running update is not assumed failed, killed or retried");
            check(running.Begin(FirmwareUpdateSimulator.Outcome.Exit1)=="PreviousAttempt",
                "in-flight reservation prevents replay");
            var incomplete=New("incomplete");
            check(incomplete.Begin(FirmwareUpdateSimulator.Outcome.ReservationOnly)=="ReviewRequired"&&incomplete.LaunchCount==0&&
                incomplete.Observe().Status=="ReviewRequired","reservation without launch needs review");
            File.WriteAllText(incomplete.ReservationPath,"{");
            check(incomplete.Observe().Status=="ReviewRequired"&&incomplete.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="PreviousAttempt",
                "partial reservation preserved and cannot authorize replay");
            var changed=New("changed");
            changed.Begin(FirmwareUpdateSimulator.Outcome.Exit0);changed.Reboot(plan.TargetVersion);changed.ChangeIdentity();
            check(changed.Observe().Status=="ReviewRequired","replacement hardware not reported as successful");
            var wrong=New("wrong",plan with{PackageSha256=new string('9',64)});
            check(wrong.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="Blocked"&&wrong.LaunchCount==0&&!File.Exists(wrong.ReservationPath),
                "unapproved package rejected before reservation");
            var restart=New("restarted",device:local with{Boot=local.Boot! with{LastBootUtc=now.AddSeconds(-1)}});
            check(restart.Begin(FirmwareUpdateSimulator.Outcome.Exit0)=="Blocked"&&restart.LaunchCount==0,
                "changed prelaunch boot blocks execution");

            // Exercise all fixed production adapters, without running executables.
            foreach(string adapter in new[]{"ThinkPad-WINUPTP","ThinkPad-WINUPTP64","ThinkCentre-Flash-SCCM",
                "ThinkCentre-Flash64-SCCM","ThinkStation-Flash-SCCM","ThinkStation-Flashx64-SCCM"})
            {
                var cmd=FirmwareSilentPolicy.Command(adapter);
                var manifest=plan with{Adapter=adapter,Files=[new(cmd.FileName,100,new string('A',64))]};
                FirmwareSilentPolicy.Validate(manifest);
                var code=FirmwareSilentPolicy.Interpret(cmd,cmd.Family=="ThinkPad"?1:0);
                check(code==(cmd.Family=="ThinkPad"?("VendorStaged",3010):("VendorExitReview",3)),
                    adapter+" documented return interpretation");
                check(FirmwareSilentPolicy.Interpret(cmd,5)==("VendorExitReview",3),adapter+" unknown vendor result requires review");
                var before=local.Boot!;
                var launch=new FirmwareVerificationIntent(2,"Silent",now,pin,manifest,before);
                var sameBoot=before with{BiosVersion=manifest.TargetVersion,ObservedUtc=now.AddMinutes(1)};
                check(FirmwareVerification.Evaluate(manifest,pin,launch,sameBoot,code.Item2).Status=="AwaitingRestartOrReview",
                    adapter+" target string without new boot cannot establish update");
            }

            // Actual production queue and dashboard policies consume the
            // synthetic observations, not an independent fake decision engine.
            var later=await FirmwareQueue.CheckAsync(job.Queue,t=>t==local.Target?success.Device:
                DeviceFor(t,success.Now),success.Now);
            check(later.Status=="ReviewWave"&&later.WaveForReview==2,"observed pilot enables next wave for review only");
            var hold=await FirmwareQueue.CheckAsync(job.Queue,t=>t==local.Target?source.Device:
                DeviceFor(t,source.Now),source.Now);
            check(hold.Status=="Hold"&&hold.WaveForReview is null,"unchanged pilot BIOS holds rollout");

            string reports=Path.Combine(root,"reports");Directory.CreateDirectory(reports);
            string own=Path.Combine(reports,local.Target);Directory.CreateDirectory(own);
            var waitingBytes=FirmwareReportDelivery.Encode(waiting,observed.CapturedUtc);
            FirmwareReportDelivery.PublishBytes(own,waitingBytes);
            var waitingDashboard=FirmwareDashboard.Import(reports,waiting.CapturedUtc,job,pin);
            check(waitingDashboard.Waiting==1&&waitingDashboard.Observed==0,"dashboard reflects waiting pilot");
            var observedBytes=FirmwareReportDelivery.Encode(observed,observed.CapturedUtc);
            FirmwareReportDelivery.PublishBytes(own,observedBytes);
            FirmwareReportDelivery.PublishBytes(own,observedBytes);
            var dashboard=FirmwareDashboard.Import(reports,observed.CapturedUtc,job,pin);
            check(dashboard.Observed==1&&dashboard.Waiting==0&&dashboard.History.Length==2&&dashboard.Issues.Length==0,
                "dashboard retains history and observes successful later boot");
            File.WriteAllBytes(Path.Combine(reports,"duplicate.json"),observedBytes);
            dashboard=FirmwareDashboard.Import(reports,observed.CapturedUtc,job,pin);
            check(dashboard.Observed==1&&dashboard.Duplicates==1&&dashboard.History.Length==2,
                "repeated delivery is deduplicated by real dashboard");
        }
        finally{Directory.Delete(root,true);}

        FleetFirmwareDevice DeviceFor(string target,DateTimeOffset time)
        {
            var t=job.Queue.Targets.Single(x=>x.Target==target);
            return new(target,"Complete","Synthetic unchanged device",t.Model,job.Queue.MachineType,
                job.Queue.WindowsVersion,t.Before.BiosVersion,t.Before with{ObservedUtc=time});
        }
    }
}
