using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class TaskSchedulerFixture
{
    internal static void Test(bool systemExecution)
    {
        var now=DateTimeOffset.UtcNow;
        string target="native-ci.example.invalid";
        string pin=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string packagePin=new string('A',64),signerPin=new string('B',64);
        var candidate=new FirmwareCandidate("test-bios","M3AKT20A","2026-01-01",
            "https://download.lenovo.com/pccbbs/test/test.xml","https://download.lenovo.com/pccbbs/test/test.exe",null,"");
        var cache=new FirmwareCacheEntry(1,packagePin,signerPin,candidate);
        var observation=new FirmwareBootObservation("12AB","M3AKT19A",new string('C',64),now.AddHours(-1),now);
        var queue=new FirmwareQueuePlan(1,now,"12AB","11",cache,1,1,
            [new(target,"12AB0001US",1,observation)],[]);
        var job=new FirmwareWaveJob(1,now,now,pin,queue,1,@"\\files.example.invalid\Packages");
        var manifest=new FirmwareSilentPlan(1,"ThinkCentre-Flash-SCCM","12AB","M3AKT19A",candidate.Id,
            candidate.Version,pin,packagePin,signerPin,[new("Flash.cmd",100,new string('D',64))]);
        var plan=FirmwareReportingPlanner.Create(job,pin,manifest,pin,"dc.example.invalid","example.invalid",
            [new(target,"S-1-5-21-123-456-789-1001")],@"\\files.example.invalid\Reports",
            @"C:\LBM-Validation\LenovoBIOSManager.Cli.exe",@"C:\LBM-ValidationData\Job.json",
            @"C:\LBM-ValidationData\Spool",now);
        var spec=FirmwareClientSetupPolicy.Rebuild(plan,now);
        string nativeXml=FirmwareClientSetup.TaskXmlForCom(spec.TaskXml);
        if(!spec.TaskXml.StartsWith("<?xml",StringComparison.Ordinal)||
            nativeXml.StartsWith("<?xml",StringComparison.Ordinal)||
            !System.Xml.Linq.XNode.DeepEquals(System.Xml.Linq.XDocument.Parse(spec.TaskXml).Root,
                System.Xml.Linq.XDocument.Parse(nativeXml).Root))
            throw new InvalidOperationException("FAIL: COM encoding conversion must preserve the approved task body.");
        Console.WriteLine("PASS: COM encoding conversion preserves the approved task XML body");
        object? service=null,folder=null,validation=null;
        try
        {
            service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",throwOnError:true)!)
                ??throw new InvalidOperationException("Task Scheduler COM unavailable.");
            dynamic scheduler=service;scheduler.Connect();folder=scheduler.GetFolder(@"\");
            // Use the exact production validation-only call. The unique name
            // and nonexistent fixture paths are never registered or executed.
            FirmwareClientSetup.RequireNewTask(folder!,spec.TaskName);
            validation=FirmwareClientSetup.ValidateNewTask(folder!,spec);
            Release(validation);validation=null;
            FirmwareClientSetup.RequireNewTask(folder!,spec.TaskName);
            Console.WriteLine("PASS: native Task Scheduler accepts generated reporting XML without registering a task");
            bool rejected=false;
            try
            {
                validation=FirmwareClientSetup.ValidateNewTask(folder!,spec with{TaskXml="<not-a-task/>"});
            }
            catch(COMException){rejected=true;}
            if(!rejected)throw new InvalidOperationException("FAIL: native Task Scheduler accepted malformed task XML.");
            FirmwareClientSetup.RequireNewTask(folder!,spec.TaskName);
            Console.WriteLine("PASS: native Task Scheduler rejects malformed XML without registering a task");
            if(systemExecution)SystemTaskExecutionFixture.Test(folder!,spec);
        }
        finally{Release(validation);Release(folder);Release(service);}
    }
    private static void Release(object? item)
    {
        if(item is not null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
    }
}
