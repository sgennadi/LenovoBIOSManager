using System.Xml;
using System.Xml.Linq;
using System.Globalization;

namespace LenovoBiosManager.Core;

public sealed record DeploymentHealthItem(string Name,string Status,string Detail,string Recommendation);
public sealed record DeploymentHealthReport(DateTimeOffset StartedUtc,DateTimeOffset FinishedUtc,string? Target,
    string Identity,DeploymentHealthItem[] Checks,bool Completed,bool Cancelled=false,bool NotTargeted=false)
{
    public string Status=>Cancelled?"Cancelled":Checks.Any(c=>c.Status=="Error")?"Blocked":
        NotTargeted?"NotTargeted":!Completed?"Blocked":
        Checks.Length==0||Checks.Any(c=>c.Status!="Pass")?"ReviewRequired":"ChecksPassed";
    public int ExitCode=>Status switch{"ChecksPassed" or "NotTargeted"=>0,"ReviewRequired"=>3,"Cancelled"=>130,_=>2};
    public string Scope=>"Read-only observations; no flash authorization, repair, task execution or proof of SMB write access.";
}

public static class DeploymentHealthPolicy
{
    public static string? TaskDifference(FirmwareClientSetupSpec spec,string xml)
    {
        try
        {
            XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
            XElement Parse(string value)
            {
                if(value.Length is <1 or >262144)throw new InvalidDataException("Task XML size outside limit.");
                using var source=new StringReader(value);
                using var reader=XmlReader.Create(source,new XmlReaderSettings{
                    DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144});
                var root=XDocument.Load(reader).Root;
                if(root?.Name!=ns+"Task")throw new InvalidDataException("Unexpected task root.");
                return root;
            }
            XElement Child(XElement parent,string name)=>parent.Elements(ns+name).Single();
            string Value(XElement parent,string name)=>Child(parent,name).Value;
            bool Flag(XElement parent,string name,bool fallback)
            {
                var elements=parent.Elements(ns+name).ToArray();
                return elements.Length==0?fallback:XmlConvert.ToBoolean(elements.Single().Value);
            }
            TimeSpan Duration(XElement parent,string name)=>XmlConvert.ToTimeSpan(Value(parent,name));
            DateTimeOffset Date(XElement parent,string name)=>DateTimeOffset.Parse(Value(parent,name),
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal);
            var actual=Parse(xml);var expected=Parse(spec.TaskXml);
            var actions=Child(actual,"Actions");
            var action=actions.Elements().Single();
            if(action.Name!=ns+"Exec"||Value(action,"Command")!=spec.Executable||
                Value(action,"Arguments")!=spec.Arguments||
                action.Elements().Any(e=>e.Name!=ns+"Command"&&e.Name!=ns+"Arguments"&&
                    (e.Name!=ns+"WorkingDirectory"||e.Value.Length!=0)))
                return "Registered action differs from fixed reporting-only action.";
            var principal=Child(actual,"Principals").Elements().Single();
            if(principal.Name!=ns+"Principal"||Value(principal,"RunLevel")!="HighestAvailable"||
                string.IsNullOrWhiteSpace((string?)principal.Attribute("id"))||
                (string?)actions.Attribute("Context")!=(string?)principal.Attribute("id"))
                return "Task principal context differs.";
            // Native provider checks the actual account SID and logon type.
            var settings=Child(actual,"Settings");
            if(Value(settings,"MultipleInstancesPolicy")!="IgnoreNew"||
                Duration(settings,"ExecutionTimeLimit")!=TimeSpan.FromMinutes(15)||
                !Flag(settings,"Enabled",true)||!Flag(settings,"StartWhenAvailable",false)||
                Flag(settings,"DisallowStartIfOnBatteries",true)||Flag(settings,"StopIfGoingOnBatteries",true))
                return "Registered task settings differ.";
            var triggers=Child(actual,"Triggers");var wanted=Child(expected,"Triggers");
            if(triggers.Elements().Count()!=2)return "Unexpected task triggers.";
            var boot=Child(triggers,"BootTrigger");var time=Child(triggers,"TimeTrigger");
            var wb=Child(wanted,"BootTrigger");var wt=Child(wanted,"TimeTrigger");
            if(!Flag(boot,"Enabled",true)||!Flag(time,"Enabled",true)||
                Duration(boot,"Delay")!=TimeSpan.FromMinutes(2)||
                Date(boot,"EndBoundary")!=Date(wb,"EndBoundary")||
                Date(time,"StartBoundary")!=Date(wt,"StartBoundary")||
                Date(time,"EndBoundary")!=Date(wt,"EndBoundary"))
                return "Registered trigger timing differs.";
            var repeat=Child(time,"Repetition");
            if(Duration(repeat,"Interval")!=TimeSpan.FromHours(2)||
                Duration(repeat,"Duration")!=TimeSpan.FromDays(3)||Flag(repeat,"StopAtDurationEnd",false))
                return "Registered repetition differs.";
            return null;
        }
        catch(Exception ex) when(ex is XmlException or InvalidOperationException or FormatException or InvalidDataException or OverflowException or ArgumentException)
        {return "Task XML could not be matched ("+ex.GetType().Name+").";}
    }
}
