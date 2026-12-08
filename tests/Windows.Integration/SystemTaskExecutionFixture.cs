using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

internal static class SystemTaskExecutionFixture
{
    // CI-only test: a fixed identity command, never a firmware action.
    internal static void Test(object folder,FirmwareClientSetupSpec reportingSpec)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")
            throw new InvalidOperationException("Explicit disposable CI opt-in required.");
        string drive=Path.GetPathRoot(Environment.SystemDirectory)!;
        string id=Guid.NewGuid().ToString("N");
        var root=new DirectoryInfo(Path.Combine(drive,"LBM-system-fixture-"+id));
        var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(root,acl);
        string name="LBM-SystemFixture-"+id;
        string marker=Path.Combine(root.FullName,"identity.csv");
        object? validated=null,registered=null,running=null;
        bool created=false;
        dynamic native=folder;
        try
        {
            FirmwareReportingInfrastructure.VerifyAcl(root,acl);
            BootPathTrust.RequireTrusted(root.FullName);
            string cmd=Path.Combine(Environment.SystemDirectory,"cmd.exe");
            string whoami=Path.Combine(Environment.SystemDirectory,"whoami.exe");
            foreach(string path in new[]{cmd,whoami,marker})
                if(path.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is ':' or '\\' or '.' or '-' or '_')))
                    throw new InvalidOperationException("Unsupported fixture path.");
            BootPathTrust.RequireTrusted(Environment.SystemDirectory,"cmd.exe","whoami.exe");
            string args="/d /c "+whoami+" /user /fo csv /nh > "+marker;
            var doc=XDocument.Parse(reportingSpec.TaskXml);
            XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
            var task=doc.Root!;
            task.Element(ns+"Triggers")!.Remove();
            var info=task.Element(ns+"RegistrationInfo")!;
            info.Element(ns+"Description")!.Value="Disposable CI identity fixture; no firmware operation.";
            info.Element(ns+"URI")!.Value="\\"+name;
            var settings=task.Element(ns+"Settings")!;
            settings.Element(ns+"StartWhenAvailable")!.Value="false";
            settings.Element(ns+"ExecutionTimeLimit")!.Value="PT1M";
            var exec=task.Element(ns+"Actions")!.Element(ns+"Exec")!;
            exec.Element(ns+"Command")!.Value=cmd;
            exec.Element(ns+"Arguments")!.Value=args;
            var spec=reportingSpec with{TaskName=name,Executable=cmd,Arguments=args,TaskXml=task.ToString()};
            validated=FirmwareClientSetup.ValidateNewTask(folder,spec);
            Release(validated);validated=null;
            registered=FirmwareClientSetup.CreateNewReportingTask(folder,spec);
            if(registered is null)throw new InvalidOperationException("Missing fixture task registration result.");
            created=true;
            dynamic actual=registered;
            Assert((string)actual.Path=="\\"+name&&(bool)actual.Enabled,"native create-only fixture registration");
            var readback=XDocument.Parse((string)actual.Xml).Root!;
            var action=readback.Element(ns+"Actions")!.Elements().Single();
            Assert(action.Name==ns+"Exec"&&action.Element(ns+"Command")?.Value==cmd&&
                action.Element(ns+"Arguments")?.Value==args&&
                !(readback.Element(ns+"Triggers")?.HasElements??false),"native fixture exact action and no automatic triggers");
            bool blocked=false;
            try{FirmwareClientSetup.RequireNewTask(folder,name);}catch(InvalidDataException){blocked=true;}
            Assert(blocked,"native existing task name refused");
            Assert(!File.Exists(marker),"no automatic fixture execution on registration");
            running=actual.Run(null);
            var timer=Stopwatch.StartNew();
            bool finished=false;
            while(timer.Elapsed<TimeSpan.FromSeconds(60))
            {
                int state=(int)actual.State;
                if(File.Exists(marker)&&state!=2&&state!=4)
                {finished=true;break;}
                Thread.Sleep(250);
            }
            Assert(finished,"native SYSTEM identity fixture completed");
            Assert((int)actual.LastTaskResult==0,"native SYSTEM task returned zero");
            BootPathTrust.RequireTrusted(root.FullName,"identity.csv");
            string output=File.ReadAllText(marker).Trim();
            Assert(output.EndsWith(",\"S-1-5-18\"",StringComparison.Ordinal),
                "native task executed as LocalSystem SID S-1-5-18");
        }
        finally
        {
            try
            {
                if(created)
                {
                    // Only a task successfully created with our unique name.
                    dynamic actual=registered!;
                    if((int)actual.State is 2 or 4)actual.Stop(0);
                    native.DeleteTask(name,0);
                    FirmwareClientSetup.RequireNewTask(folder,name);
                    Console.WriteLine("PASS: native fixture task removed");
                }
            }
            finally
            {
                Release(running);Release(registered);Release(validated);
                Directory.Delete(root.FullName,true);
            }
        }
    }
    private static void Assert(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException("FAIL: "+label);
        Console.WriteLine("PASS: "+label);
    }
    private static void Release(object? item)
    {
        if(item is not null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
    }
}
