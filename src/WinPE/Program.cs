using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace LenovoBiosManager.WinPE
{
    internal static partial class Program
    {
        private static int Main(string[] args)
        {
            if(args.Length==1&&args[0]=="--help")
            {
                Console.WriteLine("LenovoBIOSManager.WinPE.exe scan --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe audit --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe audit --log-directory <absolute-local-directory> --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe inventory-usb --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe inventory-usb --drive <drive-letter> --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe sdbm-status --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe svp-plan <exact-model> <exact-bios> --silent");
                Console.WriteLine("LenovoBIOSManager.WinPE.exe svp-initialize <exact-model> <exact-bios> --stdin --silent");
                Console.WriteLine("Initial SVP pilot: verified SDBM only; no interactive password prompts.");
                return 0;
            }
            if(args.Length==1&&args[0]=="--self-test")return SelfTest();
            if(args.Length==2&&args[0]=="inventory-usb"&&args[1]=="--silent")return ExportInventoryUsb(null);
            if(args.Length==4&&args[0]=="inventory-usb"&&args[1]=="--drive"&&args[3]=="--silent")return ExportInventoryUsb(args[2]);
            if(args.Length==2&&args[0]=="audit"&&args[1]=="--silent")return Audit(null);
            if(args.Length==4&&args[0]=="audit"&&args[1]=="--log-directory"&&args[3]=="--silent")return Audit(args[2]);
            if(args.Length==4&&args[0]=="svp-plan"&&args[3]=="--silent")
                return InitialSvp(args[1],args[2],false);
            if(args.Length==5&&args[0]=="svp-initialize"&&args[3]=="--stdin"&&args[4]=="--silent")
                return InitialSvp(args[1],args[2],true);
            if(args.Length!=2||args[1]!="--silent"||
                (args[0]!="scan"&&args[0]!="sdbm-status"))
            {
                Console.Error.WriteLine("Invalid command. Use --help.");
                return 2;
            }
            return Scan(args[0],Console.Out);
        }

        private static int Scan(string command,System.IO.TextWriter output)
        {
            try
            {
                bool pe=IsPe();
                var warnings=new List<string>();
                var hardware=Read("root\\cimv2","Win32_ComputerSystem",warnings,"Manufacturer","Model");
                var bios=Read("root\\cimv2","Win32_BIOS",warnings,"SMBIOSBIOSVersion");
                string manufacturer=Single(hardware,0),model=Single(hardware,1),version=Single(bios,0);
                bool lenovo=string.Equals(manufacturer.Trim(),"LENOVO",StringComparison.OrdinalIgnoreCase);
                string mode="NotQueried",passwordState="",opcode="NotQueried",legacy="NotQueried";
                if(pe&&lenovo)
                {
                    var state=Read("root\\wmi","Lenovo_BiosPasswordSettings",warnings,"PasswordState");
                    passwordState=Single(state,0);
                    mode=ReadSdbm(warnings);
                    opcode=Probe("Lenovo_WmiOpcodeInterface",warnings);
                    legacy=Probe("Lenovo_SetBiosPassword",warnings);
                }
                string status=Status(pe,lenovo,model,version,mode,passwordState,warnings.Count);
                output.WriteLine(Json(new[]{
                    Pair("Status",status),Pair("WinPE",pe?"Yes":"No"),
                    Pair("Manufacturer",manufacturer),Pair("Model",model),Pair("BiosVersion",version),
                    Pair("Sdbm",mode),Pair("PasswordState",passwordState),
                    Pair("OpcodeClass",opcode),Pair("LegacyPasswordClass",legacy),
                    Pair("Scope","Read-only observation; no write capability authorized."),
                    Pair("Warnings",string.Join(" | ",warnings))
                }));
                if(command=="sdbm-status")return status=="SdbmActiveNoPassword"?0:2;
                return pe&&lenovo&&Known(model)&&Known(version)&&warnings.Count==0?0:2;
            }
            catch(Exception ex)
            {
                output.WriteLine(Json(new[]{Pair("Status","Unavailable"),Pair("Error",ex.GetType().Name)}));
                return 2;
            }
        }

        private static bool IsPe()
        {
            // MiniNT is an environment indicator, not proof of firmware SDBM.
            using(var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT",false))
                return key!=null;
        }

        private static string Probe(string name,List<string> warnings)
        {
            try
            {
                using(var schema=new ManagementClass(new ManagementScope(@"root\wmi"),new ManagementPath(name),null))
                    schema.Get();
                return "Present";
            }
            catch(ManagementException ex)
            {
                if(ex.ErrorCode==ManagementStatus.InvalidClass||ex.ErrorCode==ManagementStatus.NotFound)
                    return "NotExposed";
                warnings.Add(name+": "+ex.ErrorCode);
                return "Unavailable";
            }
            catch(Exception ex){warnings.Add(name+": "+ex.GetType().Name);return "Unavailable";}
        }

        private static string ReadSdbm(List<string> warnings)
        {
            string presence=Probe("Lenovo_SystemDeploymentBootMode",warnings);
            if(presence!="Present")return presence;
            var rows=Read(@"root\wmi","Lenovo_SystemDeploymentBootMode",warnings,"CurrentSetting");
            return Mode(Single(rows,0));
        }

        internal static string Mode(string value)
        {
            if(value=="Enable")return "Active";
            if(value=="Disable")return "Inactive";
            return "Unknown";
        }

        private static List<string[]> Read(string ns,string cls,List<string> warnings,params string[] properties)
        {
            var rows=new List<string[]>();
            try
            {
                using(var query=new ManagementObjectSearcher(new ManagementScope(ns),
                    new ObjectQuery("SELECT "+string.Join(",",properties)+" FROM "+cls),
                    new EnumerationOptions{Timeout=TimeSpan.FromSeconds(20),ReturnImmediately=true}))
                using(var result=query.Get())
                {
                    foreach(ManagementObject row in result)
                    {
                        using(row)
                            rows.Add(properties.Select(p=>Convert.ToString(row[p],CultureInfo.InvariantCulture)??"").ToArray());
                        if(rows.Count>1)break;
                    }
                }
                if(rows.Count!=1)warnings.Add(cls+": expected exactly one instance");
            }
            catch(Exception ex){warnings.Add(cls+": "+ex.GetType().Name);rows.Clear();}
            return rows;
        }

        private static string Single(List<string[]> rows,int index)
        {return rows.Count==1?rows[0][index]:"";}

        private static bool Known(string value)
        {return !string.IsNullOrWhiteSpace(value)&&!value.Equals("Unknown",StringComparison.OrdinalIgnoreCase);}

        internal static string Status(bool pe,bool lenovo,string model,string bios,string mode,string password,int warnings)
        {
            if(!pe)return "NotWinPE";
            if(!lenovo)return "NotLenovoOrUnknown";
            uint mask;
            if(warnings!=0||!Known(model)||!Known(bios)||
                !uint.TryParse(password,NumberStyles.None,CultureInfo.InvariantCulture,out mask))
                return "IncompleteInventory";
            if(mode=="NotExposed")return "SdbmNotExposed";
            if(mode!="Active")return mode=="Inactive"?"SdbmInactive":"SdbmUnknown";
            if(mask!=0)return "SdbmActivePasswordPresent";
            return "SdbmActiveNoPassword";
        }

        private static KeyValuePair<string,string> Pair(string key,string value)
        {return new KeyValuePair<string,string>(key,value);}

        private static string Quote(string value)
        {
            var s=new StringBuilder("\"");
            foreach(char c in value??"")
            {
                if(c=='"'||c=='\\')s.Append('\\').Append(c);
                else if(c<32||c>126)s.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
                else s.Append(c);
            }
            return s.Append('"').ToString();
        }

        private static string Json(IEnumerable<KeyValuePair<string,string>> fields)
        {return "{"+string.Join(",",fields.Select(p=>Quote(p.Key)+":"+Quote(p.Value)))+"}";}

        private static int SelfTest()
        {
            int passed=0;
            Action<bool> check=ok=>{if(!ok)throw new InvalidOperationException("WinPE policy self-test failed.");passed++;};
            check(Mode("Enable")=="Active");
            check(Mode("Disable")=="Inactive");
            check(Mode("Enabled")=="Unknown");
            check(Mode("")=="Unknown");
            check(Status(true,true,"12AB","BIOS","Active","0",0)=="SdbmActiveNoPassword");
            check(Status(true,true,"12AB","BIOS","Active","2",0)=="SdbmActivePasswordPresent");
            check(Status(true,true,"12AB","BIOS","Inactive","0",0)=="SdbmInactive");
            check(Status(true,true,"12AB","BIOS","NotExposed","0",0)=="SdbmNotExposed");
            check(Status(false,true,"12AB","BIOS","Active","0",0)=="NotWinPE");
            check(Status(true,false,"12AB","BIOS","Active","0",0)=="NotLenovoOrUnknown");
            check(Status(true,true,"12AB","BIOS","Active","",0)=="IncompleteInventory");
            check(Status(true,true,"12AB","BIOS","Active","0",1)=="IncompleteInventory");
            check(Status(true,true,"","BIOS","Active","0",0)=="IncompleteInventory");
            check(Quote("a\"\\\n")=="\"a\\\"\\\\\\u000a\"");
            check(ValidInitialSecret("Test9"));
            check(ValidInitialSecret("TestOnly1234"));
            check(!ValidInitialSecret("abcd"));
            check(!ValidInitialSecret("Test;123"));
            check(!ValidInitialSecret("Test,123"));
            check(!ValidInitialSecret("Test123456789"));
            check(ReadInitialSecret(new System.IO.StringReader("Test9\r\n"))=="Test9");
            check(ReadInitialSecret(new System.IO.StringReader("Test9\nOther"))==null);
            check(ReadInitialSecret(new System.IO.StringReader("Test9"))=="Test9");
            check(ReadInitialSecret(new System.IO.StringReader("Test9\n\n"))==null);
            check(ReadInitialSecret(new System.IO.StringReader(new string('A',13)))==null);
            var calls=new List<string>();
            var result=InitialSvpSequence("TestOnly9",s=>{calls.Add(s);return true;},s=>{calls.Add(s);return true;});
            check(result=="SavedPendingReboot"&&calls.SequenceEqual(new[]{"pap,TestOnly9,TestOnly9,ascii,us","TestOnly9,ascii,us"}));
            calls.Clear();
            result=InitialSvpSequence("TestOnly9",s=>{calls.Add(s);return false;},s=>{calls.Add(s);return true;});
            check(result=="SetNotAcknowledged"&&calls.Count==1);
            result=InitialSvpSequence("TestOnly9",s=>true,s=>false);
            check(result=="SaveNotAcknowledged");
            result=InitialSvpSequence("TestOnly9",s=>{throw new Exception("TestOnly9");},s=>true);
            check(result=="UnknownWriteState");
            result=InitialSvpSequence("invalid,secret",s=>{throw new Exception();},s=>{throw new Exception();});
            check(result=="Blocked");
            AuditSelfTest(check);
            UsbInventorySelfTest(check);
            Console.WriteLine(passed+" WinPE simulated policy tests passed (no WMI or firmware access).");
            return 0;
        }
    }
}
