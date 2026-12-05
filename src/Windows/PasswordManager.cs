using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class PasswordManager
{
    private const string MutexName=@"Global\LenovoBiosManager_Preview_Write";
    public static PasswordRotationStatus Inspect()=>PasswordRotation.Inspect(new WmiProvider().Scan());

    public static PasswordRotationResult Rotate(PasswordRotationStatus expected,string current,string replacement)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator required.",0);
        try
        {
            using var mutex=new Mutex(false,MutexName);
            bool owned=false;
            try
            {
                try{owned=mutex.WaitOne(TimeSpan.Zero);}
                catch(AbandonedMutexException){owned=true;return new("Blocked","Previous BIOS operation interrupted. Inspect firmware before retrying.",0);}
                if(!owned)return new("Blocked","Another BIOS write is running.",0);
                var actual=Inspect();
                if(!actual.Eligible||actual.Mode!=expected.Mode||actual.Family!=expected.Family)
                    return new("Blocked","Firmware capability changed or is unavailable; reopen and inspect.",0);
                string? validation=PasswordRotation.Validate(actual,current,replacement);
                if(validation is not null)return new("Blocked",validation,0);
                string cls=actual.Mode=="Opcode"?"Lenovo_WmiOpcodeInterface":"Lenovo_SetBiosPassword";
                string method=actual.Mode=="Opcode"?"WmiOpcodeInterface":"SetBiosPassword";
                var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                    Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate});
                using var query=new ManagementObjectSearcher(scope,new ObjectQuery($"SELECT * FROM {cls}"),
                    new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(25)});
                using var instances=query.Get();
                if(instances.Count!=1)return new("Blocked","Password API must expose exactly one instance.",0);
                foreach(ManagementObject instance in instances)
                {
                    using(instance)
                    {
                        using var schema=instance.GetMethodParameters(method);
                        if(schema is null)return new("Blocked","Password method input unavailable.",0);
                        var parameters=schema.Properties.Cast<PropertyData>().ToArray();
                        if(parameters.Length!=1||!parameters[0].Name.Equals("Parameter",StringComparison.OrdinalIgnoreCase)||
                            parameters[0].Type!=CimType.String||parameters[0].IsArray)
                            return new("Blocked","Unexpected password method schema.",0);
                        string parameter=parameters[0].Name;
                        // One local WMI instance for the complete sequence. No
                        // PowerShell, shell commands, credential files or logs.
                        return PasswordRotation.Execute(actual,current,replacement,command=>
                        {
                            using var input=instance.GetMethodParameters(method);
                            input[parameter]=command;
                            try
                            {
                                using var output=instance.InvokeMethod(method,input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)});
                                if(output is null)return "Unavailable";
                                var value=output.Properties.Cast<PropertyData>().FirstOrDefault(p=>
                                    p.Name.Equals("return",StringComparison.OrdinalIgnoreCase)||
                                    p.Name.Equals("ReturnValue",StringComparison.OrdinalIgnoreCase))?.Value;
                                return value is string s&&s.Equals("Success",StringComparison.OrdinalIgnoreCase)?"Success":"Not acknowledged";
                            }
                            finally
                            {
                                // Release the WMI input value as soon as possible.
                                // Managed strings and native provider buffers cannot
                                // be guaranteed to be wiped from process memory.
                                try{input[parameter]="";}catch{}
                            }
                        });
                    }
                }
                return new("Blocked","Password API instance unavailable.",0);
            }
            finally{if(owned)mutex.ReleaseMutex();}
        }
        catch(Exception){return new("UnknownWriteState","Password operation could not be completed. Diagnostic details suppressed. Inspect firmware before retrying.",0);}
    }
}
