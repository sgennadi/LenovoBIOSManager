using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Threading;

namespace LenovoBiosManager.WinPE
{
    internal static partial class Program
    {
        // Narrow ASCII pilot, not a claim about the firmware's password limits.
        // Firmware remains responsible for enforcing its existing password policy.
        internal static bool ValidInitialSecret(string value)
        {
            return value!=null&&value.Length>=5&&value.Length<=12&&value.All(c=>
                (c>='A'&&c<='Z')||(c>='a'&&c<='z')||(c>='0'&&c<='9'));
        }

        internal static string ReadInitialSecret(TextReader reader)
        {
            // Exactly one bounded ASCII line, optionally terminated by LF/CRLF.
            // The trusted producer must close stdin; no console prompts.
            var chars=new char[12];int count=0;
            try
            {
                while(true)
                {
                    int c=reader.Read();
                    if(c==-1)break;
                    if(c=='\r'||c=='\n')
                    {
                        if(c=='\r'&&reader.Read()!='\n')return null;
                        if(reader.Read()!=-1)return null;
                        break;
                    }
                    if(count==chars.Length||!((c>='A'&&c<='Z')||
                        (c>='a'&&c<='z')||(c>='0'&&c<='9')))return null;
                    chars[count++]=(char)c;
                }
                var value=new string(chars,0,count);
                return ValidInitialSecret(value)?value:null;
            }
            finally{Array.Clear(chars,0,chars.Length);}
        }

        internal static string InitialSvpSequence(string secret,Func<string,bool> set,Func<string,bool> save)
        {
            if(!ValidInitialSecret(secret))return "Blocked";
            try
            {
                // Lenovo's documented first-SVP workflow in SDBM uses the
                // new value in both password positions, then saves with it.
                if(!set("pap,"+secret+","+secret+",ascii,us"))return "SetNotAcknowledged";
                if(!save(secret+",ascii,us"))return "SaveNotAcknowledged";
                return "SavedPendingReboot";
            }
            catch(Exception){return "UnknownWriteState";}
        }

        private static int SvpResult(string status,string message,int code,string state="")
        {
            Console.WriteLine(Json(new[]{Pair("Status",status),Pair("Message",message),Pair("PasswordState",state)}));
            return code;
        }

        private static string CheckInitialSvp(string expectedModel,string expectedBios)
        {
            if(!IsPe())return "WinPE required.";
            using(var identity=WindowsIdentity.GetCurrent())
                if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    return "Already elevated administrator or SYSTEM required.";
            if(!Known(expectedModel)||!Known(expectedBios)||expectedModel.Length>256||expectedBios.Length>256||
                expectedModel.Any(char.IsControl)||expectedBios.Any(char.IsControl))
                return "Exact reviewed model and BIOS version required.";
            var warnings=new List<string>();
            var hardware=Read(@"root\cimv2","Win32_ComputerSystem",warnings,"Manufacturer","Model");
            var bios=Read(@"root\cimv2","Win32_BIOS",warnings,"SMBIOSBIOSVersion");
            if(!string.Equals(Single(hardware,0).Trim(),"LENOVO",StringComparison.OrdinalIgnoreCase)||
                Single(hardware,1)!=expectedModel||Single(bios,0)!=expectedBios)
                return "Local Lenovo model or BIOS differs from the approved target.";
            var mode=ReadSdbm(warnings);
            var pw=Read(@"root\wmi","Lenovo_BiosPasswordSettings",warnings,"PasswordState");
            if(warnings.Count!=0||Status(true,true,expectedModel,expectedBios,mode,Single(pw,0),warnings.Count)!="SdbmActiveNoPassword")
                return "Active SDBM and password state zero must be directly observed.";
            return null;
        }

        private static int InitialSvp(string model,string bios,bool apply)
        {
            string secret=null;bool attempted=false,owned=false;
            try
            {
                using(var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write"))
                {
                    try
                    {
                        try{owned=mutex.WaitOne(0);}
                        catch(AbandonedMutexException){owned=true;return SvpResult("Blocked","Previous BIOS operation interrupted.",2);}
                        if(!owned)return SvpResult("Blocked","Another BIOS operation is active.",2);
                        string reason=CheckInitialSvp(model,bios);
                        if(reason!=null)return SvpResult("Blocked",reason,2);
                        // Resolve exact singleton methods and their input schemas
                        // before receiving any password or invoking firmware.
                        using(var set=InitialMethod.Open("Lenovo_SetBiosPassword","SetBiosPassword"))
                        using(var save=InitialMethod.Open("Lenovo_SaveBiosSettings","SaveBiosSettings"))
                        {
                            string marker=Path.Combine(Environment.SystemDirectory,"LenovoBIOSManager-InitialSVP.attempt");
                            if(File.Exists(marker))return SvpResult("Blocked","Prior initial-SVP attempt marker exists. Inspect firmware; no retry.",2);
                            if(!apply)return SvpResult("ReviewRequired",
                                "SDBM active, no BIOS passwords and expected method schemas observed. Confirm model-specific password requirements before deployment.",0);
                            if(!Console.IsInputRedirected)
                                return SvpResult("Blocked","A trusted redirected stdin producer is required; no console prompt.",2);
                            secret=ReadInitialSecret(Console.In);
                            if(secret==null)return SvpResult("Blocked","Unsupported or incomplete secret input. Pilot accepts one 5-12 character ASCII alphanumeric value.",2);
                            reason=CheckInitialSvp(model,bios);
                            if(reason!=null)return SvpResult("Blocked",reason,2);
                            // A session-local marker contains no credential. It
                            // prevents accidental retries while this WinPE image
                            // is running, including failed/ambiguous attempts.
                            using(var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            {
                                byte[] data=System.Text.Encoding.ASCII.GetBytes("Initial SVP attempt; do not retry automatically.\r\n");
                                stream.Write(data,0,data.Length);stream.Flush(true);
                            }
                            attempted=true;
                            string result=InitialSvpSequence(secret,set.Invoke,save.Invoke);
                            if(result!="SavedPendingReboot")
                                return SvpResult(result,"Firmware outcome not verified. No retry, fallback, password logging or reboot.",3);
                            var warnings=new List<string>();
                            string state=Single(Read(@"root\wmi","Lenovo_BiosPasswordSettings",warnings,"PasswordState"),0);
                            if(warnings.Count!=0||(state!="0"&&state!="2"))
                                return SvpResult("UnknownWriteState","Set and Save acknowledged but password-state readback unavailable or unexpected. Inspect firmware.",3);
                            return SvpResult("SavedPendingReboot","Set and Save acknowledged. Restart manually or through deployment policy, then verify the new SVP physically. No automatic reboot.",3010,state);
                        }
                    }
                    finally{if(owned)mutex.ReleaseMutex();}
                }
            }
            catch(Exception)
            {
                // Never expose raw WMI output, exception text or input values.
                return SvpResult(attempted?"UnknownWriteState":"Blocked",
                    attempted?"Firmware state uncertain; inspect before any retry.":"Pre-write validation unavailable. No firmware mutation attempted.",
                    attempted?3:2);
            }
            finally{secret=null;}
        }

        private sealed class InitialMethod:IDisposable
        {
            private readonly ManagementObject instance;
            private readonly string method,parameter;
            private InitialMethod(ManagementObject instance,string method,string parameter)
            {this.instance=instance;this.method=method;this.parameter=parameter;}

            internal static InitialMethod Open(string cls,string method)
            {
                var scope=new ManagementScope(@"root\wmi",new ConnectionOptions{
                    Authentication=AuthenticationLevel.PacketPrivacy,Impersonation=ImpersonationLevel.Impersonate});
                using(var query=new ManagementObjectSearcher(scope,new ObjectQuery("SELECT * FROM "+cls),
                    new EnumerationOptions{Timeout=TimeSpan.FromSeconds(25)}))
                using(var rows=query.Get())
                {
                    if(rows.Count!=1)throw new InvalidDataException("Expected a single firmware instance.");
                    foreach(ManagementObject item in rows)
                    {
                        try
                        {
                            using(var schema=item.GetMethodParameters(method))
                            {
                                if(schema==null)throw new InvalidDataException("Missing method parameters.");
                                var properties=schema.Properties.Cast<PropertyData>().ToArray();
                                if(properties.Length!=1||
                                    !properties[0].Name.Equals("parameter",StringComparison.OrdinalIgnoreCase)||
                                    properties[0].Type!=CimType.String||properties[0].IsArray)
                                    throw new InvalidDataException("Unexpected method schema.");
                                return new InitialMethod(item,method,properties[0].Name);
                            }
                        }
                        catch{item.Dispose();throw;}
                    }
                }
                throw new InvalidDataException("Missing firmware instance.");
            }

            internal bool Invoke(string value)
            {
                using(var input=instance.GetMethodParameters(method))
                {
                    input[parameter]=value;
                    try
                    {
                        using(var output=instance.InvokeMethod(method,input,new InvokeMethodOptions{Timeout=TimeSpan.FromSeconds(30)}))
                        {
                            if(output==null)return false;
                            var p=output.Properties.Cast<PropertyData>().FirstOrDefault(x=>
                                x.Name.Equals("return",StringComparison.OrdinalIgnoreCase)||
                                x.Name.Equals("ReturnValue",StringComparison.OrdinalIgnoreCase));
                            return p!=null&&p.Value is string&&
                                ((string)p.Value).Equals("Success",StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    finally{try{input[parameter]="";}catch{}}
                }
            }
            public void Dispose(){instance.Dispose();}
        }
    }
}
