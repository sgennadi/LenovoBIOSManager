using System.Text.Json;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

static int Help()
{
    Console.WriteLine($"""
    Lenovo BIOS Manager {ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly())} (unofficial)
    scan [--json]
    ad-discover [auto|DC-FQDN] --silent
    ad-ou <auto|DC-FQDN> [base-DN] --silent
    ad-search <auto|DC-FQDN> <computer-prefix> [base-DN] --silent
    remote-scan <computer-name|FQDN|IP> --silent
    remote-scan-batch <targets.json> [--parallel <1-8>] --silent
    enterprise-inventory-plan <auto|DC-FQDN> <base-DN> <prefix|-> --silent
    enterprise-inventory-list <domain> <base-DN> <prefix|-> --silent
    enterprise-inventory-run <job-guid> <auto|DC-FQDN> <1-8> --silent
    enterprise-inventory-service-check <job-guid> <auto|DC-FQDN> <1-8> --silent
    enterprise-inventory-service <job-guid> <auto|DC-FQDN> <1-8> --silent (SCM only)
    enterprise-inventory-retry <source-job-guid> <auto|DC-FQDN> --silent
    enterprise-inventory-status <job-guid> --silent
    enterprise-inventory-dashboard <job-guid> <status|models|firmware|diagnostics|changes> <offset> <1-500> --silent
    enterprise-inventory-history <source-job-guid> <computer-FQDN> <offset> <1-500> --silent
    enterprise-inventory-results <job-guid> <offset> <1-500> [--filter all|pending|complete|notlenovo|review] --silent
    fleet-profile-plan <targets.json> <profile.json> <new-manifest.json> [--existing-svp | --auto-auth] --silent
    fleet-profile-apply <manifest.json> <approved-sha256> <local-journal-parent> [--stdin] --silent
    fleet-profile-dispatch <manifest.json> <approved-sha256> <local-journal-parent> <check|apply> --silent
    fleet-profile-observe <manifest.json> <approved-sha256> --silent
    fleet-profile-publish <manifest.json> <approved-sha256> <report-share-root> <local-spool-directory> --silent
    compliance-profile <batch.json> <profile.json> --silent
    compliance-snapshot <batch.json> <reference.json> --silent
    export <new-file.json>
    winpe-iso <injection-folder> <wim-sha256> <local-parent> <auto|ADK-root> [--bootex] --silent
    iso-inspect <image.iso>
    iso-prepare <image.iso> <local-parent> [--backup-bcd]
    wim-download <wim-url> <wim-sha256> <sdi-url> <sdi-sha256> <local-parent> [--allow-http] [--backup-bcd]
    wim-inspect <boot.wim>
    winpe-inject <boot.wim> <source-sha256> <WinPE.exe> <tool-sha256> <local-parent> [--adk <auto|ADK-root>] --silent
    wim-preflight <prepared-folder>
    wim-status
    wim-cleanup-plan <operation-journal-folder>
    wim-cleanup <operation-journal-folder> --confirm
    wim-schedule <prepared-folder> --confirm
    wim-cancel <loader-guid> --confirm
    wim-prepare <boot.wim> <boot.sdi> <local-parent> [--backup-bcd]
    wim-prepare-media <mounted-iso-root> <local-parent> [--backup-bcd]
    boot-list
    boot-next <BootNNNN> --confirm [--recovery-ready]
    boot-cancel <BootNNNN> --confirm
    capabilities
    pilot-evidence --silent
    pilot-dashboard <report-folder> --silent
    pilot-acceptance-template <tested-version> <reviewed-zip-sha256> <new-manifest.json> --silent
    pilot-acceptance-check <manifest.json> <tested-version> <reviewed-zip-sha256> <evidence-folder> --silent
    pilot-domain-evidence <ReportingPlan.json> <reviewed-plan-sha256> --silent
    password-status
    firmware-check
    firmware-preflight
    firmware-install-plan <package-folder> <package-sha256> <signer-certificate-sha256>
    firmware-extract <package-folder> <package-sha256> <signer-sha256> <adapter> --silent
    firmware-silent-manifest <package-folder> <adapter>
    firmware-install <package-folder> <approved-manifest-sha256> --silent
    firmware-verify <package-folder> <approved-manifest-sha256> --silent
    firmware-inspect <package.exe> [expected-sha256]
    firmware-download <catalog-package-id> <expected-sha256> <local-parent>
    firmware-catalog <machine-type> <10|11>
    firmware-cache <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <cache-directory> --silent
    firmware-stage <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <share-root> <local-cache-directory> --silent
    firmware-client-readiness <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <local-cache-directory> --silent
    fleet-firmware-review <targets.json> --silent
    fleet-firmware-queue <review.json> <machine-type> <10|11> <package-id> <package-sha256> <signer-cert-sha256> <pilot-count> <wave-size> --silent
    fleet-firmware-queue-check <queue.json> <reviewed-queue-sha256> --silent
    fleet-firmware-stage-job <queue.json> <reviewed-queue-sha256> <share-root> <new-job.json> --silent
    firmware-run-stage-job <job.json> <reviewed-job-sha256> <local-cache-directory> --silent
    firmware-run-approved-wave <job.json> <reviewed-job-sha256> <local-package-folder> <approved-manifest-sha256> --silent
    firmware-wave-result <reviewed-job-sha256> <package-sha256> <approved-manifest-sha256> --silent
    firmware-publish-result <job.json> <reviewed-job-sha256> <approved-manifest-sha256> <report-share-root> <local-spool-directory> --silent
    fleet-reporting-plan <job.json> <reviewed-job-sha256> <Silent.json> <approved-manifest-sha256> <auto|DC-FQDN> <report-share-root> <client-cli-path> <client-job-path> <client-spool-path> <empty-export-directory> --silent
    reporting-infrastructure <ReportingPlan.json> <reviewed-plan-sha256> <existing-local-parent> <check|apply> --silent
    profile-reporting-plan <manifest.json> <approved-sha256> <auto|DC-FQDN> <report-share-root> <client-cli-path> <client-manifest-path> <client-spool-path> <empty-export-directory> --silent
    profile-reporting-infrastructure <ProfileReportingPlan.json> <reviewed-plan-sha256> <existing-local-parent> <check|apply> --silent
    profile-reporting-client-setup <ProfileReportingPlan.json> <reviewed-plan-sha256> <approved-cli-sha256> <check|apply> --silent
    reporting-client-setup <ReportingPlan.json> <reviewed-plan-sha256> <approved-cli-sha256> <check|apply> --silent
    deployment-health <ReportingPlan.json> <reviewed-plan-sha256> <approved-cli-sha256> --silent
    app-update-check <stable|preview> --silent
    app-package-check <zip> <version> <approved-sha256> --silent
    app-update-stage <zip> <version> <approved-sha256> <protected-parent> --silent
    app-version-verify <zip> <version> <approved-sha256> <protected-parent> --silent
    firmware-dashboard <report-folder> --silent
    firmware-dashboard <report-folder> <job.json> <reviewed-job-sha256> --silent
    auth-setting-status
    inspect-setting <exact-setting-name>
    selections <exact-setting-name>
    profile-capture <inventory.json> <new-profile.json> <profile-name> <exact-setting-name> [...]
    profile-plan <profile.json>
    profile-plan-svp <profile.json>
    profile-apply <profile.json> <approved-plan.json> --confirm
    compare <reference.json> <current.json>
    verify <reference.json>
    plan <exact-setting-name> <new-value>
    apply <exact-setting-name> <expected-old-value> <new-value> --confirm
    Apply requires elevation, a password-free BIOS, a supported pilot setting,
    firmware-reported choices and an exact expected value. Never reboots automatically.
    """);
    return 0;
}
try
{
    var provider = new WmiProvider();
    if (args.Length == 0 || args is ["--help"] or ["-h"]) return Help();
    if(args is ["app-package-check",var appZip,var appVersion,var appDigest,"--silent"])
    {
        using var input=new FileStream(appZip,FileMode.Open,FileAccess.Read,FileShare.Read);
        var report=ApplicationPackage.Inspect(input,appVersion,appDigest);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return 0;
    }
    if(args is ["app-version-verify",var verifyAppZip,var verifyAppVersion,var verifyAppPin,var verifyAppParent,"--silent"])
    {
        var report=ApplicationPackageStage.VerifyInstalled(verifyAppZip,verifyAppVersion,verifyAppPin,verifyAppParent);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return 0;
    }
    if(args is ["app-update-stage",var stageZip,var stageVersion,var stageDigest,var stageParent,"--silent"])
    {
        var report=ApplicationPackageStage.Stage(stageZip,stageVersion,
            ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly()),stageDigest,stageParent);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return 0;
    }
    if(args is ["app-update-check",var appChannel,"--silent"]&&appChannel is ("stable" or "preview"))
    {
        using var cts=new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel=(_,e)=>{e.Cancel=true;cts.Cancel();};
        Console.CancelKeyPress+=onCancel;
        try
        {
            var update=await ApplicationUpdates.CheckAsync(ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly()),appChannel,cts.Token);
            Console.WriteLine(JsonSerializer.Serialize(update,Codec.Json));return update.ExitCode;
        }
        catch(OperationCanceledException){return 130;}
        finally{Console.CancelKeyPress-=onCancel;}
    }
    if(args.Length is 2 or 3&&args[0]=="ad-discover"&&args[^1]=="--silent")
    {
        var result=ActiveDirectoryInventory.Discover(args.Length==3?args[1]:"auto");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Complete"?0:result.Status=="Partial"?3:2;
    }
    if(args.Length is 3 or 4&&args[0]=="ad-ou"&&args[^1]=="--silent")
    {
        var result=ActiveDirectoryInventory.Children(args[1],args.Length==4?args[2]:null);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Complete"?0:result.Status=="Partial"?3:2;
    }
    if(args.Length is 4 or 5&&args[0]=="ad-search"&&args[^1]=="--silent")
    {
        var result=ActiveDirectoryInventory.Search(args[1],args[2],args.Length==5?args[3]:null);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Complete"?0:result.Status=="Partial"?3:2;
    }
    if(args.Length>0&&args[0].StartsWith("enterprise-inventory-",StringComparison.Ordinal))
        return await EnterpriseInventoryCli.RunAsync(args);
    if(args.Length is 3 or 5&&args[0]=="remote-scan-batch"&&args[^1]=="--silent")
    {
        int degree=RemoteBatchInventory.DefaultParallelism;
        if(args.Length==5&&(args[2]!="--parallel"||
            !int.TryParse(args[3],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out degree)||
            degree<1||degree>RemoteBatchInventory.MaxParallelism))
        {Console.Error.WriteLine("Parallelism must be 1-8.");return 2;}
        string[] targets;
        try
        {
            using var file=File.OpenRead(args[1]);
            if(file.Length is <=0 or >131072)throw new InvalidDataException("Target JSON exceeds size limit.");
            targets=RemoteBatchInventory.Targets(JsonSerializer.Deserialize<string[]>(file)??[]);
        }
        catch(Exception ex){Console.Error.WriteLine("Invalid target list: "+ex.Message);return 2;}
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await RemoteBatchInventory.RunAsync(targets,degree,RemoteBiosInventory.Scan,null,cancellation.Token);
            using var output=Console.OpenStandardOutput();
            JsonSerializer.Serialize(output,result,Codec.Json);output.Flush();
            return result.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args.Length is 5 or 6&&args[0]=="fleet-profile-plan"&&args[^1]=="--silent"&&
        (args.Length==5||args[4] is "--existing-svp" or "--auto-auth"))
    {
        string targetList=args[1],fleetProfilePath=args[2],fleetOutput=args[3];
        var mode=args.Length==5?FleetProfileAuthorization.PasswordFree:
            args[4]=="--auto-auth"?FleetProfileAuthorization.AutoDetect:FleetProfileAuthorization.ExistingSvp;
        string[] targets;
        using(var stream=File.OpenRead(targetList))
        {
            if(stream.Length is <=0 or >131072)throw new InvalidDataException("Invalid target list size.");
            targets=RemoteBatchInventory.Targets(JsonSerializer.Deserialize<string[]>(stream)??[]);
        }
        var profile=SmartProfiles.Load(fleetProfilePath);
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var manifest=await FleetProfileDeployment.PlanAsync(profile,targets,(target,p)=>RemoteBiosInventory.PlanProfile(target,p,mode),
                cancellation:cancellation.Token);
            var exported=FleetProfileDeployment.Export(fleetOutput,manifest);
            Console.WriteLine(JsonSerializer.Serialize(new{Status="PreparedForReview",exported.Path,
                exported.Sha256,exported.ReadyCount,exported.AlreadyMatchedCount,exported.BlockedCount},Codec.Json));
            return manifest.Targets.Any(t=>t.Status=="NotStarted")?130:manifest.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["fleet-profile-publish",var profilePublishManifest,var profilePublishHash,var profilePublishShare,var profilePublishSpool,"--silent"])
    {
        var result=FleetProfileReportPublisher.Publish(profilePublishManifest,profilePublishHash,profilePublishShare,profilePublishSpool);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if(args.Length==4&&args[0]=="fleet-profile-observe"&&args[3]=="--silent")
    {
        var observation=FleetProfileObservationClient.Read(args[1],args[2]);
        Console.WriteLine(JsonSerializer.Serialize(observation,Codec.Json));
        return observation.Status=="ObservedMatched"?0:3;
    }
    if(args.Length==6&&args[0]=="fleet-profile-dispatch"&&args[5]=="--silent"&&args[4] is ("check" or "apply"))
    {
        var result=FleetProfileLocalDeployment.Dispatch(args[1],args[2],args[3],args[4]=="apply");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if(args.Length is 5 or 6&&args[0]=="fleet-profile-apply"&&args[^1]=="--silent"&&
        (args.Length==5||args[4]=="--stdin"))
    {
        bool withSvp=args.Length==6;
        if(withSvp&&!Console.IsInputRedirected)
        {Console.Error.WriteLine("Existing SVP requires redirected stdin from a trusted local producer.");return 2;}
        var result=FleetProfileLocalDeployment.Apply(args[1],args[2],args[3],withSvp?Console.In:null);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if(args.Length==4&&args[0] is ("compliance-profile" or "compliance-snapshot")&&args[3]=="--silent")
    {
        FleetComplianceReport result;
        try
        {
            var batch=FleetCompliance.LoadBatch(args[1]);
            result=args[0]=="compliance-profile"?FleetCompliance.Compare(batch,SmartProfiles.Load(args[2])):
                FleetCompliance.Compare(batch,ProfileComparison.LoadSnapshot(args[2]));
        }
        catch(Exception ex){Console.Error.WriteLine("Invalid comparison input: "+ex.Message);return 2;}
        using var output=Console.OpenStandardOutput();
        JsonSerializer.Serialize(output,result,Codec.Json);output.Flush();
        return result.ExitCode;
    }
    if(args is ["fleet-firmware-queue",var queueReview,var queueMt,var queueOs,var queueId,var queueHash,var queueSigner,var queuePilot,var queueSize,"--silent"])
    {
        if(!int.TryParse(queuePilot,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int pilot)||
            !int.TryParse(queueSize,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int waveSize))
            return 2;
        using var input=File.OpenRead(queueReview);
        if(input.Length is <=0 or >64*1024*1024)throw new InvalidDataException("Invalid fleet review size.");
        var review=JsonSerializer.Deserialize<FleetFirmwareReviewReport>(input,Codec.Json)??throw new InvalidDataException("Empty fleet review.");
        var plan=FirmwareQueue.Create(review,queueMt,queueOs,queueId,queueHash,queueSigner,pilot,waveSize,DateTimeOffset.UtcNow);
        Console.WriteLine(JsonSerializer.Serialize(plan,Codec.Json));return 0;
    }
    if(args is ["fleet-firmware-stage-job",var jobQueuePath,var jobQueueHash,var jobShare,var jobOutput,"--silent"])
    {
        string share=FirmwareSharePolicy.ShareRoot(jobShare);
        var started=DateTimeOffset.UtcNow;
        var queue=FirmwareQueue.Load(jobQueuePath,jobQueueHash,started);
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var check=await FirmwareQueue.CheckAsync(queue,RemoteBiosInventory.ReadFirmwareDevice,started,cancellation.Token);
            if(cancellation.IsCancellationRequested||check.Status=="Cancelled")
            {Console.WriteLine(JsonSerializer.Serialize(check,Codec.Json));return 130;}
            if(check.Status!="ReviewWave")
            {Console.WriteLine(JsonSerializer.Serialize(check,Codec.Json));return 3;}
            var job=FirmwareWaveJobs.Create(queue,jobQueueHash,check,share,started,DateTimeOffset.UtcNow);
            string digest=FirmwareWaveJobs.Export(jobOutput,job,DateTimeOffset.UtcNow);
            Console.WriteLine(JsonSerializer.Serialize(new{Status="StageJobForReview",job.Wave,
                Targets=queue.Targets.Count(t=>t.Wave==job.Wave),Path=Path.GetFullPath(jobOutput),Sha256=digest,
                Note="Review and distribute the job digest independently. No firmware execution."},Codec.Json));
            return 0;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["firmware-run-stage-job",var stageJobPath,var stageJobHash,var stageJobCache,"--silent"])
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await FirmwareWaveClient.RunAsync(stageJobPath,stageJobHash,stageJobCache,cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["fleet-firmware-queue-check",var queuePath,var reviewedQueueHash,"--silent"])
    {
        var now=DateTimeOffset.UtcNow;
        var plan=FirmwareQueue.Load(queuePath,reviewedQueueHash,now);
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var report=await FirmwareQueue.CheckAsync(plan,RemoteBiosInventory.ReadFirmwareDevice,now,cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return report.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["fleet-firmware-review",var firmwareTargets,"--silent"])
    {
        using var input=File.OpenRead(firmwareTargets);
        if(input.Length is <=0 or >131072)throw new InvalidDataException("Invalid target list size.");
        var targets=RemoteBatchInventory.Targets(JsonSerializer.Deserialize<string[]>(input)??[]);
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await FleetFirmwareUpdates.ReviewAsync(targets,cancellation:cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["remote-scan",var remoteTarget,"--silent"])
    {
        var result=RemoteBiosInventory.ScanManual(remoteTarget);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Complete"?0:result.Status=="Partial"?3:2;
    }
    if (args is ["scan"] or ["scan", "--json"])
    {
        var scan = provider.Scan();
        if (args.Length == 2) Console.WriteLine(JsonSerializer.Serialize(scan,Codec.Json));
        else
        {
            Console.WriteLine($"{scan.Manufacturer} | {scan.Model} | BIOS {scan.BiosVersion}\nPassword state: {scan.PasswordDescription}");
            foreach (var s in scan.Settings) Console.WriteLine($"{s.Name} = {s.Value}");
            foreach (var warning in scan.Warnings) Console.Error.WriteLine(warning);
        }
        return scan.IsLenovo && scan.Settings.Length > 0 ? 0 : 2;
    }
    if(args.Length>=6&&args[0]=="wim-download")
    {
        var options=args.Skip(6).ToArray();
        if(options.Length>2||options.Distinct().Count()!=options.Length||
            options.Any(o=>o is not ("--allow-http" or "--backup-bcd")))
        {Console.Error.WriteLine("Invalid wim-download options.");return 2;}
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var progress=new Progress<TransferProgress>(p=>Console.Error.WriteLine(
                p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}% ({p.Bytes}/{p.TotalBytes})":p.Stage));
            var result=await NetworkWimPreparation.PrepareAsync(args[1],args[2],args[3],args[4],args[5],
                options.Contains("--allow-http"),options.Contains("--backup-bcd"),progress,cancel.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.Status=="OfflinePrepared"?0:result.Status=="Blocked"?2:result.Status=="Cancelled"?130:3;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args.Length is 7 or 9&&args[0]=="winpe-inject"&&args[^1]=="--silent"&&
        (args.Length==7||args[6]=="--adk"))
    {
        var result=WinPeInjection.Prepare(args[1],args[2],args[3],args[4],args[5],args.Length==9?args[7]:null);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="InjectedForReview"?0:result.Status=="Blocked"?2:3;
    }
    if(args.Length is 6 or 7&&args[0]=="winpe-iso"&&args[^1]=="--silent"&&
        (args.Length==6||args[5]=="--bootex"))
    {
        var result=WinPeIsoBuilder.Build(args[1],args[2],args[3],args[4],args.Length==7);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="BuiltForReview"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["iso-inspect",var isoPath])
    {
        var result=IsoPreparation.Inspect(isoPath);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Eligible"?0:result.Status=="NotEligible"?2:3;
    }
    if(args is ["iso-prepare",_,_] or ["iso-prepare",_,_,"--backup-bcd"])
    {
        var result=await IsoPreparation.PrepareAsync(args[1],args[2],args.Length==4);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="OfflinePrepared"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["wim-cleanup-plan",var cleanupPlan])
    {
        var report=BcdCleanup.Inspect(cleanupPlan);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.Status is "Eligible" or "AlreadyAbsent"?0:2;
    }
    if(args is ["wim-cleanup",var cleanupJournal,"--confirm"])
    {
        var result=BcdCleanup.Cleanup(cleanupJournal);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status is "Cleaned" or "AlreadyAbsent"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["wim-status"])
    {
        var status=OneTimeBcd.Status();
        Console.WriteLine(JsonSerializer.Serialize(status,Codec.Json));
        return status.Status=="Unknown"?2:0;
    }
    if(args is ["wim-schedule",var bootFolder,"--confirm"])
    {
        var result=OneTimeBcd.Schedule(bootFolder);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Scheduled"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["wim-cancel",var loaderText,"--confirm"])
    {
        if(!Guid.TryParse(loaderText,out var loader)||loader==Guid.Empty)
        {Console.Error.WriteLine("Specify the exact loader GUID returned by wim-schedule.");return 2;}
        var result=OneTimeBcd.Cancel(loader);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="Cancelled"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["wim-preflight",var preparedFolder])
    {
        var readiness=WimPreflight.Inspect(preparedFolder);
        Console.WriteLine(JsonSerializer.Serialize(readiness,Codec.Json));
        return readiness.PreliminaryReady?0:2;
    }
    if(args is ["wim-inspect",var wimPath])
    {
        var info=WimReader.Inspect(wimPath);
        Console.WriteLine(JsonSerializer.Serialize(info,Codec.Json));
        return info.Eligible?0:2;
    }
    if(args is ["wim-prepare",_,_,_] or ["wim-prepare",_,_,_,"--backup-bcd"] or
        ["wim-prepare-media",_,_] or ["wim-prepare-media",_,_,"--backup-bcd"])
    {
        bool media=args[0]=="wim-prepare-media";
        var source=media?WimPreparation.MediaFiles(args[1]):(Wim:args[1],Sdi:args[2]);
        string parent=args[media?2:3];
        bool export=args.Length==(media?4:5);
        var result=await WimPreparation.PrepareAsync(source.Wim,source.Sdi,parent,export);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="OfflinePrepared"?0:result.Status=="Blocked"?2:3;
    }
    if (args is ["boot-list"])
    {
        var report=FirmwareBootReader.Read();
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.Access=="Read only" && report.Warnings.Length==0 ? 0 : 2;
    }
    if ((args is ["boot-next",_, "--confirm"] or ["boot-next",_, "--confirm","--recovery-ready"]) ||
        args is ["boot-cancel",_,"--confirm"])
    {
        if(!BootNextPolicy.TryParseId(args[1],out ushort target))
        {Console.Error.WriteLine("Use the exact BootNNNN hexadecimal identifier from boot-list.");return 2;}
        var result=args[0]=="boot-cancel"?FirmwareBootReader.Cancel(target):
            FirmwareBootReader.Schedule(target,args.Length==4);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status is "Scheduled" or "Cancelled"?0:result.Status=="Blocked"?2:3;
    }
    if(args is ["auth-setting-status"])
    {
        var capability=AuthenticatedSettings.Inspect(provider.Scan());
        Console.WriteLine(JsonSerializer.Serialize(capability,Codec.Json));
        return capability.Eligible?0:2;
    }
    if(args is ["firmware-extract",var extractFolder,var extractHash,var extractSigner,var extractAdapter,"--silent"])
    {
        var result=FirmwareSilentInstaller.ExtractApproved(extractFolder,extractHash,extractSigner,extractAdapter);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if(args is ["firmware-silent-manifest",var silentFolder,var adapter])
    {
        var manifest=FirmwareSilentInstaller.CreateManifest(silentFolder,adapter);
        string destination=Path.Combine(Path.GetFullPath(silentFolder),"Silent.json");
        using(var stream=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(stream,manifest,Codec.Json);stream.Flush(true);}
        using var input=File.OpenRead(destination);
        Console.WriteLine(JsonSerializer.Serialize(new{
            Status="ManifestCreated",Path=destination,
            Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)),
            Message="Review package provenance, extraction, vendor silent switches and exact source/target versions before approving and distributing this hash."
        },Codec.Json));
        return 0;
    }
    if(args is ["firmware-verify",var verifyFolder,var verifyHash,"--silent"])
    {
        var report=FirmwareSilentInstaller.Verify(verifyFolder,verifyHash);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.ExitCode;
    }
    if(args is ["firmware-dashboard",_,"--silent"] or ["firmware-dashboard",_,_,_,"--silent"])
    {
        var now=DateTimeOffset.UtcNow;
        var job=args.Length==5?FirmwareWaveJobs.LoadForReporting(args[2],args[3],now):null;
        var dashboard=FirmwareDashboard.Import(args[1],now,job,args.Length==5?args[3]:null);
        Console.WriteLine(JsonSerializer.Serialize(dashboard,Codec.Json));
        return dashboard.Truncated||dashboard.Issues.Length>0?3:0;
    }
    if(args is ["deployment-health",var healthPlan,var healthHash,var healthCli,"--silent"])
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var report=await DeploymentHealth.InspectAsync(healthPlan,healthHash,healthCli,token:cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return report.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["profile-reporting-plan",var prManifest,var prHash,var prDc,var prShare,var prExe,var prClientManifest,var prSpool,var prOutput,"--silent"])
    {
        var plan=ActiveDirectoryInventory.PrepareProfileReporting(prManifest,prHash,prDc,prShare,prExe,prClientManifest,prSpool);
        string digest=ProfileReportingPlanner.Export(prOutput,plan,DateTimeOffset.UtcNow);
        Console.WriteLine(JsonSerializer.Serialize(new{Status="PreparedForReview",plan.TaskName,plan.TaskEndUtc,
            Targets=plan.Folders.Length,PlanSha256=digest,Path=Path.GetFullPath(prOutput)},Codec.Json));return 0;
    }
    if(args is ["profile-reporting-infrastructure",var prInfraPlan,var prInfraPin,var prParent,var prInfraMode,"--silent"]&&prInfraMode is ("check" or "apply"))
    {
        var result=FirmwareReportingInfrastructure.RunProfile(prInfraPlan,prInfraPin,prParent,prInfraMode=="apply");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["profile-reporting-client-setup",var prSetupPlan,var prSetupPin,var prExePin,var prSetupMode,"--silent"]&&prSetupMode is ("check" or "apply"))
    {
        var result=FirmwareClientSetup.RunProfile(prSetupPlan,prSetupPin,prExePin,prSetupMode=="apply");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["reporting-client-setup",var clientSetupPlan,var clientSetupPin,var clientSetupExePin,var clientSetupMode,"--silent"]&&clientSetupMode is ("check" or "apply"))
    {
        var result=FirmwareClientSetup.Run(clientSetupPlan,clientSetupPin,clientSetupExePin,clientSetupMode=="apply");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["reporting-infrastructure",var infraPlan,var infraHash,var infraParent,var infraMode,"--silent"]&&infraMode is ("check" or "apply"))
    {
        var result=FirmwareReportingInfrastructure.Run(infraPlan,infraHash,infraParent,infraMode=="apply");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["fleet-reporting-plan",var reportingJob,var reportingHash,var reportingManifest,var reportingManifestHash,
        var reportingDc,var reportingShare,var reportingExe,var reportingClientJob,var reportingSpool,var reportingOutput,"--silent"])
    {
        var plan=ActiveDirectoryInventory.PrepareFirmwareReporting(reportingJob,reportingHash,reportingManifest,
            reportingManifestHash,reportingDc,reportingShare,reportingExe,reportingClientJob,reportingSpool);
        FirmwareReportingPlanner.Export(reportingOutput,plan);
        Console.WriteLine(JsonSerializer.Serialize(new{Status="PreparedForReview",plan.TaskName,plan.TaskEndUtc,
            Targets=plan.Folders.Length,Path=Path.GetFullPath(reportingOutput),
            Note="Review the generated task and ACL plan. No infrastructure changes performed."},Codec.Json));
        return 0;
    }
    if(args is ["firmware-publish-result",var publishJob,var publishHash,var publishManifest,var publishShare,var publishSpool,"--silent"])
    {
        var result=FirmwareReportPublisher.Publish(publishJob,publishHash,publishManifest,publishShare,publishSpool);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["firmware-wave-result",var resultJobHash,var resultPackageHash,var resultManifestHash,"--silent"])
    {
        var result=FirmwareWaveResultClient.Read(resultJobHash,resultPackageHash,resultManifestHash);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["firmware-run-approved-wave",var executeJob,var executeJobHash,var executeFolder,var executeManifestHash,"--silent"])
    {
        var result=FirmwareWaveExecutionClient.Run(executeJob,executeJobHash,executeFolder,executeManifestHash);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));return result.ExitCode;
    }
    if(args is ["firmware-install",var silentPackage,var manifestHash,"--silent"])
    {
        var result=FirmwareSilentInstaller.Run(silentPackage,manifestHash);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if(args is ["firmware-install-plan",var installFolder,var installHash,var signerHash])
    {
        var result=FirmwareInstaller.Inspect(installFolder,installHash,signerHash);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="ReviewBeforeLaunch"?0:2;
    }
    if(args is ["firmware-preflight"])
    {
        var report=FirmwarePreflight.Inspect();
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.Status=="Blocked"?2:0;
    }
    if(args is ["firmware-client-readiness",var readyMachine,var readyOs,var readyPackage,var readyHash,var readySigner,var readyPath,"--silent"])
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await FirmwareClientInspection.InspectAsync(readyMachine,readyOs,readyPackage,readyHash,readySigner,
                readyPath,cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.ExitCode;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["firmware-stage",var stageMachine,var stageOs,var stagePackage,var stageHash,var stageSigner,var stageShare,var stagePath,"--silent"])
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await FirmwarePackageCache.StageFromShareAsync(stageMachine,stageOs,stagePackage,stageHash,stageSigner,
                stageShare,stagePath,token:cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.Status is "StagedForReview" or "ReusedForReview"?0:result.Status=="Cancelled"?130:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["firmware-cache",var cacheMachine,var cacheOs,var cachePackage,var cacheHash,var cacheSigner,var cachePath,"--silent"])
    {
        using var cancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var result=await FirmwarePackageCache.PrepareAsync(cacheMachine,cacheOs,cachePackage,cacheHash,cacheSigner,
                cachePath,token:cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.Status is "CachedForReview" or "ReusedForReview"?0:result.Status=="Cancelled"?130:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["firmware-download",var firmwareId,var firmwareHash,var firmwareParent])
    {
        using var downloadCancellation=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;downloadCancellation.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var progress=new Progress<TransferProgress>(p=>Console.Error.WriteLine(
                p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}%":p.Stage));
            var result=await FirmwarePackageDownload.DownloadAsync(firmwareId,firmwareHash,firmwareParent,
                null,progress,downloadCancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
            return result.Status=="DownloadedForReview"?0:result.Status=="Cancelled"?130:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
    if(args is ["firmware-inspect",_] or ["firmware-inspect",_,_])
    {
        var result=FirmwareSignature.Inspect(args[1],args.Length==3?args[2]:null);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status=="TrustedSignature"?0:2;
    }
    if(args is ["firmware-check"] or ["firmware-catalog",_,_])
    {
        var report=args.Length==1?await FirmwareUpdates.CheckLocalAsync():
            await FirmwareUpdates.CheckAsync(args[1],args[2]);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.Status is "ReviewCandidates" or "NoCatalogCandidates"?0:2;
    }
    if(args is ["password-status"])
    {
        var result=PasswordManager.Inspect();
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Eligible?0:2;
    }
    if (args is ["pilot-acceptance-template",var acceptanceVersion,var acceptanceZip,var acceptancePath,"--silent"])
    {
        var now=DateTimeOffset.UtcNow;
        var manifest=PilotAcceptance.Create(acceptanceVersion,acceptanceZip,now);
        PilotAcceptance.SaveNew(acceptancePath,manifest,now);
        Console.WriteLine(JsonSerializer.Serialize(manifest,Codec.Json));return 0;
    }
    if (args is ["pilot-acceptance-check",var reviewPath,var reviewVersion,var reviewZip,var evidenceFolder,"--silent"])
    {
        using var cts=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cts.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var report=PilotAcceptance.Check(reviewPath,reviewVersion,reviewZip,evidenceFolder,DateTimeOffset.UtcNow,cts.Token);
            Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));return report.ExitCode;
        }
        catch(OperationCanceledException){return 130;}
        finally{Console.CancelKeyPress-=handler;}
    }
    if (args is ["pilot-dashboard",var pilotFolder,"--silent"])
    {
        using var cts=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cts.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            var dashboard=PilotDashboard.Import(pilotFolder,DateTimeOffset.UtcNow,cts.Token);
            Console.WriteLine(JsonSerializer.Serialize(dashboard,Codec.Json));return dashboard.ExitCode;
        }
        catch(OperationCanceledException){return 130;}
        finally{Console.CancelKeyPress-=handler;}
    }
    if (args is ["pilot-domain-evidence",var pilotDomainPlan,var pilotDomainHash,"--silent"])
    {
        var report=DomainPilotInspection.Inspect(pilotDomainPlan,pilotDomainHash,
            ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly()));
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.ExitCode;
    }
    if (args is ["pilot-evidence","--silent"])
    {
        var result=PilotEvidence.Collect(provider,
            ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly()),
            Environment.OSVersion.Version,System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            WmiProvider.IsAdministrator());
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.ExitCode;
    }
    if (args is ["capabilities"])
    {
        var scan=provider.Scan();
        Console.WriteLine(JsonSerializer.Serialize(BiosCapabilities.Inspect(scan),Codec.Json));
        return scan.IsLenovo && scan.Settings.Length>0 ? 0 : 2;
    }
    if (args is ["inspect-setting", var inspectName])
    {
        var report=provider.InspectChoices(provider.Scan(),inspectName);
        Console.WriteLine(JsonSerializer.Serialize(report,Codec.Json));
        return report.Choices.Length>0 ? 0 : 2;
    }
    if(args.Length>=5&&args[0]=="profile-capture")
    {
        var profile=SmartProfiles.Capture(ProfileComparison.LoadSnapshot(args[1]),args[3],args.Skip(4));
        SmartProfiles.Save(args[2],profile);
        Console.WriteLine(JsonSerializer.Serialize(profile,Codec.Json));return 0;
    }
    if(args.Length==2&&args[0] is ("profile-plan" or "profile-plan-svp"))
    {
        var profile=SmartProfiles.Load(args[1]);
        var result=SmartProfiles.Plan(profile,provider.Scan(),provider.Selections,args[0]=="profile-plan-svp");
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.AllMatched?0:2;
    }
    if(args is ["profile-apply",var approvedProfilePath,var approvedPlanPath,"--confirm"])
    {
        if(!WmiProvider.IsAdministrator()){Console.Error.WriteLine("Administrator required.");return 2;}
        var profile=SmartProfiles.Load(approvedProfilePath);
        var plan=ProfileApplyPolicy.LoadPlan(approvedPlanPath);
        var result=new ProfileApplyService(provider).Apply(profile,plan,WmiProvider.BackupDirectory);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status is "SavedPendingReboot" or "AlreadyMatched"?0:result.Status=="Blocked"?2:3;
    }
    if (args is ["compare", var referencePath, var currentPath])
    {
        var report = ProfileComparison.Compare(ProfileComparison.LoadSnapshot(referencePath), ProfileComparison.LoadSnapshot(currentPath));
        Console.WriteLine(JsonSerializer.Serialize(report,ProfileComparison.ReportJson));
        return report.Compliant ? 0 : 2;
    }
    if (args is ["verify", var snapshotPath])
    {
        var report = ProfileComparison.Compare(ProfileComparison.LoadSnapshot(snapshotPath),provider.Scan());
        Console.WriteLine(JsonSerializer.Serialize(report,ProfileComparison.ReportJson));
        return report.Compliant ? 0 : 2;
    }
    if (args is ["export", var path])
    {
        var scan = provider.Scan();
        if (!scan.IsLenovo || scan.Settings.Length == 0) { Console.Error.WriteLine("No BIOS inventory available."); return 2; }
        Codec.WriteInventory(path,scan); Console.WriteLine(Path.GetFullPath(path)); return 0;
    }
    if (args is ["selections", var name])
    {
        var scan = provider.Scan();
        if (!scan.IsLenovo || !scan.HasClass("Lenovo_GetBiosSelections") || scan.Settings.Count(s=>s.Name==name)!=1) { Console.Error.WriteLine("Selection query unsupported or ambiguous."); return 2; }
        var choices = provider.Selections(name);
        foreach (var choice in choices) Console.WriteLine(choice);
        return choices.Length > 0 ? 0 : 2;
    }
    if (args is ["plan", var setting, var desired])
    {
        var scan = provider.Scan();
        var matches = scan.Settings.Where(s=>s.Name==setting).ToArray();
        if (matches.Length != 1) { Console.Error.WriteLine("Setting missing or ambiguous."); return 2; }
        var change = new Change(setting,matches[0].Value,desired);
        var reason = Policy.Validate(scan,change,[desired]);
        if (reason is null) reason = Policy.Validate(scan,change,provider.Selections(setting));
        Console.WriteLine(JsonSerializer.Serialize(new { change, Eligible = reason is null, Reason = reason },Codec.Json));
        return reason is null ? 0 : 2;
    }
    if (args is ["apply", var item, var expected, var value, "--confirm"])
    {
        if (!WmiProvider.IsAdministrator()) { Console.Error.WriteLine("Run as administrator."); return 2; }
        var result = new ChangeService(provider).Apply(new(item,expected,value),WmiProvider.BackupDirectory);
        Console.WriteLine(JsonSerializer.Serialize(result,Codec.Json));
        return result.Status == "SavedPendingReboot" ? 0 : result.Status == "Blocked" ? 2 : 3;
    }
    Console.Error.WriteLine("Invalid arguments. Use --help."); return 2;
}
catch (Exception ex) { Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}"); return 3; }
