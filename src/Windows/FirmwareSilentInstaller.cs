using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareSilentResult(string Status,string Message,int ExitCode,
    int? VendorExitCode=null,string? Journal=null);

public sealed record FirmwareExtractionResult(string Status,string Message,int ExitCode,
    int? VendorExitCode=null,string? PackageSha256=null,string? SignerSha256=null,string? ReviewSha256=null,
    string? Adapter=null,SilentPayloadFile[]? Files=null,string? Journal=null);

public static class FirmwareSilentInstaller
{
    private const string ReviewName="Review.json",PlanName="Silent.json",PayloadName="Payload",
        IntentName="InstallerIntent.json",ResultName="InstallerResult.json",
        ExtractIntent="ExtractionIntent.json",ExtractResult="ExtractionResult.json";

    // A deployment administrator extracts the exact verified vendor package,
    // checks its release notes and supported silent switches, then approves
    // and distributes the resulting manifest hash through a trusted channel.
    public static FirmwareSilentPlan CreateManifest(string folder,string adapter)
    {
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Administrator required.");
        folder=RequireFolder(folder);
        var review=ReadReview(folder,out string reviewHash);
        var command=FirmwareSilentPolicy.Command(adapter);
        string payload=Path.Combine(folder,PayloadName);
        var files=InventoryPayload(payload);
        var plan=new FirmwareSilentPlan(1,adapter,review.Catalog.MachineType,review.Catalog.InstalledBios,
            review.Selected.Id,review.Selected.Version,reviewHash,review.Signature.Sha256!,
            review.Signature.CertificateSha256!,files);
        FirmwareSilentPolicy.Validate(plan);
        ValidateExtractionEvidence(folder,plan);
        _=command;
        return plan;
    }

    public static FirmwareExtractionResult ExtractApproved(string folder,string packageHash,string signerHash,string adapter)
    {
        string? journal=null;bool attempted=false;
        FirmwareExtractionResult Block(string message)=>new("Blocked",message,2,Journal:journal);
        try
        {
            if(!WmiProvider.IsAdministrator())return Block("Already elevated administrator or SYSTEM required.");
            if(!WimReadiness.IsSha256(packageHash)||!WimReadiness.IsSha256(signerHash))
                return Block("Independent package and signer pins required.");
            var command=FirmwareSilentPolicy.Command(adapter);
            using var bios=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
            using var boot=new Mutex(false,@"Global\LenovoBiosManager_BootNext_Write");
            bool b=false,u=false;
            try
            {
                try{b=bios.WaitOne(0);}catch(AbandonedMutexException){b=true;return Block("Previous firmware operation interrupted.");}
                if(!b)return Block("Another BIOS operation is active.");
                try{u=boot.WaitOne(0);}catch(AbandonedMutexException){u=true;return Block("Previous boot operation interrupted.");}
                if(!u)return Block("Another boot operation is active.");
                folder=RequireFolder(folder);
                var review=ReadReview(folder,out string reviewHash);
                if(!FirmwareInstallPolicy.PinsMatch(packageHash,signerHash,review.Signature.Sha256,review.Signature.CertificateSha256))
                    return Block("Review and supplied independent pins differ.");
                string exe=Path.Combine(folder,review.PackageName),payload=Path.Combine(folder,PayloadName);
                var arguments=FirmwareSilentPolicy.ExtractArguments(payload);
                string[] entries=Directory.EnumerateFileSystemEntries(folder).Select(p=>Path.GetFileName(p)).ToArray()!;
                if(entries.Length!=2||!entries.Contains(ReviewName,StringComparer.OrdinalIgnoreCase)||
                    !entries.Contains(review.PackageName,StringComparer.OrdinalIgnoreCase))
                    return Block("Extraction requires an unused package directory containing only the original EXE and Review.json.");
                var drive=new DriveInfo(Path.GetPathRoot(folder)!);
                if(drive.AvailableFreeSpace<5L*1024*1024*1024)return Block("At least 5 GiB free is required for this extraction pilot.");
                using var wrapperLock=File.OpenRead(exe);
                var signature=FirmwareSignature.Inspect(exe,packageHash);
                if(signature.Status!="TrustedSignature"||signature.ExpectedHashMatches!=true||
                    !FirmwareInstallPolicy.PinsMatch(packageHash,signerHash,signature.Sha256,signature.CertificateSha256))
                    return Block("Fresh wrapper signature or pins do not match.");
                journal=Path.Combine(folder,ExtractIntent);
                using(var intent=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(intent,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,Adapter=adapter,
                        Package=review.PackageName,PackageSha256=packageHash,SignerSha256=signerHash,ReviewSha256=reviewHash,
                        Arguments=arguments,Note="Approved extract-only wrapper invocation. No flash command authorized."},Codec.Json);
                    intent.Flush(true);
                }
                Directory.CreateDirectory(payload);
                BootPathTrust.RequireTrusted(payload);
                var start=new ProcessStartInfo(exe){WorkingDirectory=payload,UseShellExecute=false,
                    CreateNoWindow=true,RedirectStandardInput=true};
                foreach(var argument in arguments)start.ArgumentList.Add(argument);
                start.Environment["PATH"]=Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                attempted=true;
                using var process=Process.Start(start)??throw new IOException("No extraction process handle.");
                process.StandardInput.Close();
                process.WaitForExit();
                int code=process.ExitCode;
                FirmwareExtractionResult result;
                if(code!=0)
                    result=new("ExtractionFailed","Vendor wrapper returned nonzero. Partial files retained; do not install or retry automatically.",3,code,Journal:journal);
                else
                {
                    var files=InventoryPayload(payload);
                    var plan=new FirmwareSilentPlan(1,adapter,review.Catalog.MachineType,review.Catalog.InstalledBios,
                        review.Selected.Id,review.Selected.Version,reviewHash,packageHash,signerHash,files);
                    FirmwareSilentPolicy.Validate(plan);
                    result=new("ExtractedForReview","Wrapper reported extract-only success and expected entry point exists. Review extracted provenance and release notes before approving Silent.json.",0,code,
                        packageHash.ToUpperInvariant(),signerHash.ToUpperInvariant(),reviewHash,adapter,files,journal);
                }
                using(var output=new FileStream(Path.Combine(folder,ExtractResult),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(output,result,Codec.Json);output.Flush(true);}
                return result;
            }
            finally{if(u)boot.ReleaseMutex();if(b)bios.ReleaseMutex();}
        }
        catch(Exception ex){return new(attempted?"UnknownExtractionState":"Blocked",
            $"{ex.GetType().Name}: {ex.Message}. Partial files retained; no automatic retry or flash invocation.",attempted?3:2,Journal:journal);}
    }

    private static bool ValidateExtractionEvidence(string folder,FirmwareSilentPlan plan)
    {
        bool intent=File.Exists(Path.Combine(folder,ExtractIntent)),result=File.Exists(Path.Combine(folder,ExtractResult));
        if(!intent&&!result)return false; // existing manually reviewed payload workflow
        if(!intent||!result)throw new InvalidDataException("Incomplete extraction journal; payload not approved.");
        BootPathTrust.RequireTrusted(folder,ExtractIntent,ExtractResult);
        using var input=File.OpenRead(Path.Combine(folder,ExtractResult));
        if(input.Length is <=0 or >4194304)throw new InvalidDataException("Invalid extraction report size.");
        var evidence=JsonSerializer.Deserialize<FirmwareExtractionResult>(input,Codec.Json);
        if(evidence is null||evidence.Status!="ExtractedForReview"||evidence.ExitCode!=0||
            evidence.VendorExitCode!=0||evidence.Adapter!=plan.Adapter||
            !FirmwareInstallPolicy.PinsMatch(plan.PackageSha256,plan.SignerSha256,evidence.PackageSha256,evidence.SignerSha256)||
            !string.Equals(evidence.ReviewSha256,plan.ReviewSha256,StringComparison.OrdinalIgnoreCase)||
            evidence.Files is null||!FirmwareSilentPolicy.SameFiles(evidence.Files,plan.Files))
            throw new InvalidDataException("Extraction result does not match the reviewed payload.");
        return true;
    }

    public static FirmwareSilentResult Run(string folder,string expectedManifestHash)=>
        RunCore(folder,expectedManifestHash,null);

    internal static FirmwareSilentResult RunGuarded(string folder,string expectedManifestHash,
        Func<FirmwareSilentPlan,FirmwareReviewManifest,FirmwareBootObservation,string?> guard)=>
        RunCore(folder,expectedManifestHash,guard);

    private static FirmwareSilentResult RunCore(string folder,string expectedManifestHash,
        Func<FirmwareSilentPlan,FirmwareReviewManifest,FirmwareBootObservation,string?>? guard)
    {
        string? journal=null;bool attempted=false;
        FirmwareSilentResult Block(string message)=>new("Blocked",message,2,Journal:journal);
        try
        {
            if(!WmiProvider.IsAdministrator())return Block("Already elevated administrator or SYSTEM required; no UAC prompt.");
            if(!WimReadiness.IsSha256(expectedManifestHash))return Block("Trusted SHA-256 of the approved silent manifest required.");
            using var bios=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
            using var boot=new Mutex(false,@"Global\LenovoBiosManager_BootNext_Write");
            bool b=false,u=false;
            try
            {
                try{b=bios.WaitOne(0);}catch(AbandonedMutexException){b=true;return Block("Interrupted prior BIOS operation.");}
                if(!b)return Block("Another BIOS operation is active.");
                try{u=boot.WaitOne(0);}catch(AbandonedMutexException){u=true;return Block("Interrupted prior boot operation.");}
                if(!u)return Block("Another boot operation is active.");
                folder=RequireFolder(folder);
                BootPathTrust.RequireTrusted(folder,PlanName);
                using var planStream=File.OpenRead(Path.Combine(folder,PlanName));
                if(planStream.Length is <=0 or >4194304)return Block("Invalid silent manifest size.");
                string actualHash=Convert.ToHexString(SHA256.HashData(planStream));
                if(!actualHash.Equals(expectedManifestHash,StringComparison.OrdinalIgnoreCase))return Block("Silent manifest pin mismatch.");
                planStream.Position=0;
                var plan=JsonSerializer.Deserialize<FirmwareSilentPlan>(planStream,Codec.Json)
                    ??throw new InvalidDataException("Missing silent manifest.");
                FirmwareSilentPolicy.Validate(plan);
                var command=FirmwareSilentPolicy.Command(plan.Adapter);
                var review=ReadReview(folder,out string reviewHash);
                if(!reviewHash.Equals(plan.ReviewSha256,StringComparison.OrdinalIgnoreCase)||
                    !FirmwareInstallPolicy.PinsMatch(plan.PackageSha256,plan.SignerSha256,review.Signature.Sha256,review.Signature.CertificateSha256))
                    return Block("Downloaded package review does not match the approved manifest.");
                string exe=Path.Combine(folder,review.PackageName),payload=Path.Combine(folder,PayloadName);
                journal=Path.Combine(folder,IntentName);
                var entries=Directory.EnumerateFileSystemEntries(folder).Select(p=>Path.GetFileName(p)).ToArray();
                bool extracted=ValidateExtractionEvidence(folder,plan);
                string[] expected=extracted?[ReviewName,PlanName,PayloadName,review.PackageName,ExtractIntent,ExtractResult]:
                    [ReviewName,PlanName,PayloadName,review.PackageName];
                if(entries.Length!=expected.Length||expected.Any(n=>!entries.Contains(n,StringComparer.OrdinalIgnoreCase)))
                    return Block("Unexpected root entries or previous installation journal; no retry.");
                using var wrapperLock=File.OpenRead(exe);
                var signature=FirmwareSignature.Inspect(exe,plan.PackageSha256);
                if(signature.Status!="TrustedSignature"||signature.ExpectedHashMatches!=true||
                    !FirmwareInstallPolicy.PinsMatch(plan.PackageSha256,plan.SignerSha256,signature.Sha256,signature.CertificateSha256))
                    return Block("Original vendor package signature or hash mismatch.");
                if(!FirmwareSilentPolicy.SameFiles(plan.Files,InventoryPayload(payload)))
                    return Block("Extracted vendor payload differs from approved manifest.");
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var current=FirmwareUpdates.CheckLocalAsync(deadline.Token).GetAwaiter().GetResult();
                var inventory=new WmiProvider().Scan();
                var readiness=FirmwarePreflight.Inspect();
                var reason=FirmwareSilentPolicy.BlockReason(plan,review.Catalog,review.Selected,current,readiness,inventory);
                if(reason is not null)return Block(reason);
                // Recheck all extracted inputs and critical live state before
                // recording intent. Directory ACLs exclude ordinary users,
                // not another privileged process; isolate deployment hosts.
                if(!FirmwareSilentPolicy.SameFiles(plan.Files,InventoryPayload(payload)))
                    return Block("Payload changed before launch.");
                var latest=new WmiProvider().Scan();
                var finalReadiness=FirmwarePreflight.Inspect();
                reason=FirmwareSilentPolicy.BlockReason(plan,review.Catalog,review.Selected,current,finalReadiness,latest);
                if(reason is not null)return Block(reason);
                var before=FirmwareBootObservationReader.Read();
                reason=FirmwareVerification.ValidateBefore(plan,before);
                if(reason is not null)return Block(reason);
                if(guard is not null)
                {
                    reason=guard(plan,review,before);
                    if(reason is not null)return Block(reason);
                    var finalBoot=FirmwareBootObservationReader.Read();
                    if(finalBoot.MachineType!=before.MachineType||finalBoot.BiosVersion!=before.BiosVersion||
                        finalBoot.DeviceHash!=before.DeviceHash||finalBoot.LastBootUtc!=before.LastBootUtc||
                        finalBoot.ObservedUtc<before.ObservedUtc||
                        finalBoot.ObservedUtc-before.ObservedUtc>TimeSpan.FromMinutes(2))
                        return Block("Local boot observation changed or expired after execution reservation. Review required.");
                    before=finalBoot;
                }
                using(var intent=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(intent,new{Schema=2,Mode="Silent",CreatedUtc=DateTimeOffset.UtcNow,
                        PlanSha256=actualHash,Plan=plan,Before=before,Command=command,Preflight=finalReadiness,
                        Note="Approved vendor command intent. Does not establish update completion."},Codec.Json);
                    intent.Flush(true);
                }
                var start=new ProcessStartInfo(command.IsScript?Path.Combine(Environment.SystemDirectory,"cmd.exe"):
                    Path.Combine(payload,command.FileName)){
                    WorkingDirectory=payload,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
                // Only constant vendor adapter arguments, never arbitrary
                // command text or a caller-controlled executable/parameter.
                if(command.IsScript)
                {
                    start.ArgumentList.Add("/d");start.ArgumentList.Add("/c");
                    start.ArgumentList.Add(command.FileName);
                }
                foreach(string argument in command.Arguments)start.ArgumentList.Add(argument);
                start.Environment["PATH"]=Environment.SystemDirectory+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                start.Environment["COMSPEC"]=Path.Combine(Environment.SystemDirectory,"cmd.exe");
                attempted=true;
                using var process=Process.Start(start)??throw new IOException("Vendor process handle unavailable.");
                process.StandardInput.Close();
                // Never terminate or time-limit a flashing utility. The
                // orchestrator must allow it to finish; no automatic reboot.
                process.WaitForExit();
                int vendorExit=process.ExitCode;
                var interpreted=FirmwareSilentPolicy.Interpret(command,vendorExit);
                var result=new FirmwareSilentResult(interpreted.Status,
                    interpreted.Status=="VendorStaged"?
                        "WINUPTP reported silent success. Restart through deployment policy and verify BIOS version.":
                        "Vendor process exited. Consult the exact package log and return-code documentation before reboot or retry.",
                    interpreted.ExitCode,vendorExit,journal);
                using(var stream=new FileStream(Path.Combine(folder,ResultName),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(stream,result,Codec.Json);stream.Flush(true);}
                return result;
            }
            finally{if(u)boot.ReleaseMutex();if(b)bios.ReleaseMutex();}
        }
        catch(Exception ex){return new(attempted?"UnknownLaunchState":"Blocked",
            $"{ex.GetType().Name}: {ex.Message}. No interactive fallback or automatic retry.",attempted?3:2,Journal:journal);}
    }

    // Read only: never launches a package, requests a reboot, or deletes a journal.
    // Does not require the vendor executable, payload or an online catalog.
    public static FirmwareVerificationReport Verify(string folder,string expectedManifestHash)=>
        VerifyCore(folder,expectedManifestHash,null,true);

    internal static FirmwareVerificationReport VerifyGuarded(string folder,string expectedManifestHash,
        Func<FirmwareSilentPlan,FirmwareVerificationIntent,FirmwareBootObservation,string?> guard)=>
        VerifyCore(folder,expectedManifestHash,guard,false);

    private static FirmwareVerificationReport VerifyCore(string folder,string expectedManifestHash,
        Func<FirmwareSilentPlan,FirmwareVerificationIntent,FirmwareBootObservation,string?>? guard,bool writeReport)
    {
        FirmwareVerificationReport Block(string message)=>new("Blocked",message,2);
        try
        {
            if(!WmiProvider.IsAdministrator())return Block("Already elevated administrator or SYSTEM required.");
            if(!WimReadiness.IsSha256(expectedManifestHash))return Block("Approved manifest SHA-256 required.");
            using var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
            bool owned=false;
            try
            {
                try{owned=mutex.WaitOne(0);}
                catch(AbandonedMutexException){owned=true;return Block("Previous firmware operation was interrupted; inspect before verification.");}
                if(!owned)return Block("A firmware operation is active.");
                folder=RequireFolder(folder);
                BootPathTrust.RequireTrusted(folder,PlanName,IntentName);
                using var input=File.OpenRead(Path.Combine(folder,PlanName));
                if(input.Length is <=0 or >4194304)return Block("Invalid approved manifest size.");
                string digest=Convert.ToHexString(SHA256.HashData(input));
                if(!string.Equals(digest,expectedManifestHash,StringComparison.OrdinalIgnoreCase))
                    return Block("Approved manifest hash mismatch.");
                input.Position=0;
                var plan=JsonSerializer.Deserialize<FirmwareSilentPlan>(input,Codec.Json)
                    ??throw new InvalidDataException("Manifest unavailable.");
                FirmwareSilentPolicy.Validate(plan);
                using var launch=File.OpenRead(Path.Combine(folder,IntentName));
                if(launch.Length is <=0 or >8388608)return Block("Invalid launch journal size.");
                var intent=JsonSerializer.Deserialize<FirmwareVerificationIntent>(launch,Codec.Json);
                if(intent is null||intent.Schema!=2||intent.Mode!="Silent"||intent.Before is null)
                    return Block("No supported device-bound silent launch journal. Older journals cannot establish a post-launch reboot.");
                int? vendorExit=null;
                if(File.Exists(Path.Combine(folder,ResultName)))
                {
                    BootPathTrust.RequireTrusted(folder,ResultName);
                    using var resultStream=File.OpenRead(Path.Combine(folder,ResultName));
                    if(resultStream.Length is <=0 or >1048576)return Block("Invalid vendor result journal size.");
                    var previous=JsonSerializer.Deserialize<FirmwareSilentResult>(resultStream,Codec.Json);
                    if(previous is null||previous.Status is not ("VendorStaged" or "VendorExitReview")||
                        previous.VendorExitCode is null)
                        return Block("Invalid vendor result journal.");
                    vendorExit=previous.VendorExitCode;
                    var interpreted=FirmwareSilentPolicy.Interpret(FirmwareSilentPolicy.Command(plan.Adapter),vendorExit.Value);
                    if(previous.Status!=interpreted.Status||previous.ExitCode!=interpreted.ExitCode)
                        return Block("Vendor result journal inconsistent.");
                }
                var observation=FirmwareBootObservationReader.Read();
                if(guard is not null)
                {
                    var reason=guard(plan,intent,observation);
                    if(reason is not null)return Block(reason);
                }
                var report=FirmwareVerification.Evaluate(plan,digest,intent,observation,vendorExit);
                if(!writeReport)return report;
                string destination=Path.Combine(folder,$"Verification-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                report=report with{ReportPath=destination};
                using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(output,report,Codec.Json);
                    output.Flush(true);
                }
                return report;
            }
            finally{if(owned)mutex.ReleaseMutex();}
        }
        catch(Exception ex){return Block($"{ex.GetType().Name}: {ex.Message}. No firmware operation performed.");}
    }

    private static string RequireFolder(string folder)
    {
        folder=Path.GetFullPath(folder);
        string root=Path.GetPathRoot(folder)??"";
        if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
            throw new InvalidDataException("Local drive letter required.");
        var drive=new DriveInfo(root);
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local fixed NTFS directory required.");
        BootPathTrust.RequireTrusted(folder,ReviewName);
        return folder;
    }
    private static FirmwareReviewManifest ReadReview(string folder,out string hash)
    {
        using var input=File.OpenRead(Path.Combine(folder,ReviewName));
        if(input.Length is <=0 or >4194304)throw new InvalidDataException("Invalid review size.");
        hash=Convert.ToHexString(SHA256.HashData(input));input.Position=0;
        var review=JsonSerializer.Deserialize<FirmwareReviewManifest>(input,Codec.Json)
            ??throw new InvalidDataException("Missing package review.");
        if(review.Schema!=2||review.Selected is null||review.Catalog is null||review.Signature is null||
            review.PackageName!=FirmwareDownloadPolicy.PackageName(review.Selected)||
            review.Signature.Status!="TrustedSignature"||review.Signature.ExpectedHashMatches!=true||
            !WimReadiness.IsSha256(review.Signature.Sha256!)||!WimReadiness.IsSha256(review.Signature.CertificateSha256!)||
            FirmwareDownloadPolicy.Select(review.Catalog,review.Selected.Id)!=review.Selected)
            throw new InvalidDataException("A verified schema 2 downloaded package is required.");
        BootPathTrust.RequireTrusted(folder,ReviewName,review.PackageName);
        return review;
    }
    private static SilentPayloadFile[] InventoryPayload(string payload)
    {
        var result=new List<SilentPayloadFile>();int directories=0;long total=0;
        void Walk(DirectoryInfo dir,int depth)
        {
            if(depth>12||++directories>512||!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Invalid payload directory tree.");
            var children=dir.EnumerateFileSystemInfos().Take(4097).ToArray();
            if(children.Length>4096)throw new InvalidDataException("Payload directory too large.");
            BootPathTrust.RequireTrusted(dir.FullName,children.OfType<FileInfo>().Select(f=>f.Name).ToArray());
            foreach(var item in children)
            {
                if((item.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Reparse point in payload.");
                string relative=Path.GetRelativePath(payload,item.FullName).Replace('\\','/');
                if(!FirmwareSilentPolicy.ValidRelativePath(relative))throw new InvalidDataException("Unsupported payload path.");
                if(item is DirectoryInfo sub){Walk(sub,depth+1);continue;}
                if(item is not FileInfo file||result.Count>=4096||file.Length>FirmwareDownloadPolicy.MaxPackageBytes)
                    throw new InvalidDataException("Invalid payload file or file count.");
                using var input=File.OpenRead(file.FullName);
                total=checked(total+input.Length);
                if(total>4L*1024*1024*1024)throw new InvalidDataException("Payload exceeds size limit.");
                result.Add(new(relative,input.Length,Convert.ToHexString(SHA256.HashData(input))));
            }
        }
        Walk(new DirectoryInfo(payload),0);
        return result.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
