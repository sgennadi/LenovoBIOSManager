using LenovoBiosManager.Core;

// Test-only enterprise environment. Local temporary directories stand in
// for a network share. The delivery method is the production implementation,
// not a parallel model of its file-handling and scope checks.
internal static class EnterpriseSimulatorTests
{
    internal static void Run(Action<bool,string> check,FirmwareWaveJob job,FirmwareReportingPlan plan,
        FirmwareWaveResultReport report,DateTimeOffset now)
    {
        string root=Path.Combine(Path.GetTempPath(),"LBM-enterprise-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string spool=Path.Combine(root,"spool"),server=Path.Combine(root,"server");
        string target=report.Target!,other=job.Queue.Targets.First(t=>t.Target!=target).Target;
        string own=Path.Combine(server,target),foreign=Path.Combine(server,other);
        foreach(string folder in new[]{spool,server,own,foreign})Directory.CreateDirectory(folder);
        string jobHash=report.JobSha256!,manifestHash=report.ManifestSha256!;
        try
        {
            var accounts=plan.Folders.Select(f=>new FirmwareReportingAccount(f.Target,f.ComputerSid)).ToArray();
            check(FirmwareReportingInfrastructurePolicy.AccountsMatch(plan,accounts),"enterprise reviewed directory roster matches");
            check(!FirmwareReportingInfrastructurePolicy.AccountsMatch(plan,[]),"enterprise missing domain account blocked");
            var recreated=accounts.Select(a=>a with{Sid=a.Sid[..a.Sid.LastIndexOf('-')]+"-9999"}).ToArray();
            check(!FirmwareReportingInfrastructurePolicy.AccountsMatch(plan,recreated),"enterprise recreated AD computer SID blocked");
            var spec=FirmwareClientSetupPolicy.Rebuild(plan,plan.CreatedUtc);
            check(DeploymentHealthPolicy.TaskDifference(spec,spec.TaskXml)==null,"enterprise fixed reporting task");
            check(DeploymentHealthPolicy.TaskDifference(spec,spec.TaskXml.Replace("firmware-publish-result","firmware-run-approved-wave"))!=null,
                "enterprise changed task action rejected");

            byte[] bytes=FirmwareReportDelivery.Encode(report,now);
            string Queue(FirmwareWaveResultReport r)=>FirmwareReportDelivery.PublishBytes(spool,FirmwareReportDelivery.Encode(r,now),true);
            bool Send(string path,Action? source=null,Action? destination=null)=>
                FirmwareReportDelivery.DeliverPending(path,own,target,job,jobHash,manifestHash,now,
                    source??(()=>{}),destination??(()=>{}));
            bool Rejected(Action run)
            {try{run();return false;}catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException){return true;}}

            string pending=Queue(report);
            check(Rejected(()=>Send(pending,destination:()=>throw new IOException("Synthetic network outage")))&&
                File.ReadAllBytes(pending).SequenceEqual(bytes)&&Directory.GetFiles(own).Length==0,
                "enterprise offline destination preserves pending report");
            int sourceChecks=0;
            check(Rejected(()=>Send(pending,source:()=>{if(++sourceChecks==2)throw new IOException("Synthetic interruption after remote write");}))&&
                File.Exists(pending)&&Directory.GetFiles(own).Length==1,
                "enterprise interrupted acknowledgement leaves local and remote copy");
            check(Send(pending)&&!File.Exists(pending)&&Directory.GetFiles(own).Length==1,
                "enterprise reconnect resumes without duplicate publication");
            var snap=FirmwareDashboard.Import(server,now,job,jobHash);
            check(snap.Observed==1&&snap.History.Length==1&&snap.Issues.Length==0,"enterprise dashboard receives exact observation");

            string unrelated=Queue(report with{JobSha256=new string('D',64)});
            bool accessed=false;
            check(!Send(unrelated,destination:()=>accessed=true)&&File.Exists(unrelated)&&!accessed,
                "enterprise other job retained without destination access");
            string wrongManifest=Queue(report with{ManifestSha256=new string('C',64)});
            check(!Send(wrongManifest,destination:()=>accessed=true)&&File.Exists(wrongManifest)&&!accessed,
                "enterprise other manifest retained without destination access");
            string wrongDevice=Queue(report with{Target=other});
            check(Rejected(()=>Send(wrongDevice,destination:()=>accessed=true))&&File.Exists(wrongDevice)&&!accessed,
                "enterprise wrong device blocked before destination access");
            check(Directory.GetFiles(foreign).Length==0,"enterprise no file routed to another device directory");
            string corrupted=Queue(report with{Message="Synthetic damaged pending report"});
            File.WriteAllText(corrupted,"damaged");
            check(Rejected(()=>Send(corrupted,destination:()=>accessed=true))&&File.ReadAllText(corrupted)=="damaged"&&!accessed,
                "enterprise damaged spool entry retained");

            pending=Queue(report);
            string published=Path.Combine(own,FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytes)));
            File.WriteAllText(published,"conflict");
            check(Rejected(()=>Send(pending))&&File.Exists(pending)&&File.ReadAllText(published)=="conflict",
                "enterprise remote conflict preserves both copies");
            File.Delete(published); // explicit test fixture recovery, not production behavior
            check(Send(pending)&&!File.Exists(pending),"enterprise delivery succeeds after fixture conflict resolved");
            check(Directory.GetFiles(spool,"Pending-*.json").Length==4,
                "enterprise unrelated, foreign and corrupted entries remain for inspection");
            // Even an exact report copied into another device directory must
            // be rejected by the actual dashboard importer before deduplication.
            File.Copy(published,Path.Combine(foreign,Path.GetFileName(published)));
            snap=FirmwareDashboard.Import(server,now,job,jobHash);
            check(snap.Observed==1&&snap.History.Length==1&&snap.Issues.Length==1,
                "enterprise misplaced report rejected before deduplication");
        }
        finally{Directory.Delete(root,true);}
    }
}
