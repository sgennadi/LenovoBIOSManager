using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Text;

namespace LenovoBiosManager.WinPE
{
    internal static partial class Program
    {
        internal sealed class UsbDataVolume
        {
            internal readonly string Drive,Label,FileSystem;
            internal readonly int Type;
            internal readonly ulong Size,Free;
            internal readonly bool Confirmed;
            internal UsbDataVolume(string drive,string label,string fs,int type,ulong size,ulong free,bool confirmed)
            {Drive=drive;Label=label;FileSystem=fs;Type=type;Size=size;Free=free;Confirmed=confirmed;}
        }

        internal static string DriveLetter(string input)
        {
            string text=(input??"").Trim().ToUpperInvariant();
            if(text.Length==1)text+=":";
            return text.Length==2&&text[0]>='C'&&text[0]<='Z'&&text[1]==':'?text:null;
        }
        internal static bool UsbCandidate(UsbDataVolume volume,string systemDrive)
        {
            string drive=DriveLetter(volume.Drive);
            return drive!=null&&drive!="X:"&&drive!=DriveLetter(systemDrive)&&
                (volume.Type==2||volume.Type==3)&&
                new[]{"NTFS","FAT","FAT32","exFAT"}.Contains(volume.FileSystem,StringComparer.OrdinalIgnoreCase)&&
                !new[]{"VTOYEFI","EFI","ESP"}.Contains((volume.Label??"").Trim(),StringComparer.OrdinalIgnoreCase)&&
                volume.Size>=64UL*1024*1024&&volume.Free>=1024UL*1024&&
                (volume.Confirmed||volume.Type==2);
        }
        internal static UsbDataVolume ChooseUsb(IEnumerable<UsbDataVolume> volumes,string requested,string systemDrive)
        {
            var candidates=volumes.Where(v=>UsbCandidate(v,systemDrive))
                .GroupBy(v=>DriveLetter(v.Drive),StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1)
                .Select(g=>g.Single()).ToArray();
            if(requested!=null)
            {
                string drive=DriveLetter(requested);
                return drive==null?null:candidates.SingleOrDefault(v=>DriveLetter(v.Drive)==drive);
            }
            var confirmed=candidates.Where(v=>v.Confirmed).ToArray();
            if(confirmed.Length==1)return confirmed[0];
            var ventoy=confirmed.Where(v=>string.Equals(v.Label,"Ventoy",StringComparison.OrdinalIgnoreCase)).ToArray();
            return ventoy.Length==1?ventoy[0]:null;
        }

        private static string WmiText(ManagementBaseObject item,string name)
        {
            return Convert.ToString(item[name],CultureInfo.InvariantCulture)??"";
        }
        private static ulong WmiUnsigned(ManagementBaseObject item,string name)
        {
            ulong value;return ulong.TryParse(WmiText(item,name),NumberStyles.None,CultureInfo.InvariantCulture,out value)?value:0;
        }

        private static void WmiRows(string ns,string query,int limit,Action<ManagementObject> visit)
        {
            using(var searcher=new ManagementObjectSearcher(new ManagementScope(ns),new ObjectQuery(query),
                new EnumerationOptions{Timeout=TimeSpan.FromSeconds(20),ReturnImmediately=true}))
            using(var rows=searcher.Get())
            {
                int count=0;
                foreach(ManagementObject row in rows)
                    using(row)
                    {
                        if(++count>limit)throw new InvalidDataException("WMI row limit exceeded.");
                        visit(row);
                    }
            }
        }

        private static UsbDataVolume[] DiscoverUsb(List<string> warnings)
        {
            var numbers=new HashSet<ulong>();
            var letters=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                WmiRows(@"root\Microsoft\Windows\Storage","SELECT Number,BusType FROM MSFT_Disk",128,row=>{
                    ulong number;
                    if(WmiUnsigned(row,"BusType")==7&&ulong.TryParse(WmiText(row,"Number"),out number))numbers.Add(number);
                });
                if(numbers.Count>0)
                    WmiRows(@"root\Microsoft\Windows\Storage","SELECT DiskNumber,DriveLetter FROM MSFT_Partition",512,row=>{
                        ulong number;
                        if(ulong.TryParse(WmiText(row,"DiskNumber"),out number)&&numbers.Contains(number))
                        {
                            var drive=DriveLetter(WmiText(row,"DriveLetter"));if(drive!=null)letters.Add(drive);
                        }
                    });
            }
            catch(Exception){warnings.Add("StorageWMI unavailable; checking Win32 USB associations.");}
            try
            {
                WmiRows(@"root\cimv2","SELECT * FROM Win32_DiskDrive",128,disk=>{
                    string pnp=WmiText(disk,"PNPDeviceID");
                    ulong index;
                    bool usb=string.Equals(WmiText(disk,"InterfaceType"),"USB",StringComparison.OrdinalIgnoreCase)||
                        pnp.StartsWith(@"USBSTOR\",StringComparison.OrdinalIgnoreCase)||pnp.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase)||
                        (ulong.TryParse(WmiText(disk,"Index"),out index)&&numbers.Contains(index));
                    if(!usb)return;
                    try
                    {
                        using(var parts=disk.GetRelated("Win32_DiskPartition"))
                        foreach(ManagementObject part in parts)
                        using(part)
                        using(var logical=part.GetRelated("Win32_LogicalDisk"))
                        foreach(ManagementObject volume in logical)
                        using(volume)
                        {
                            var drive=DriveLetter(WmiText(volume,"DeviceID"));if(drive!=null)letters.Add(drive);
                        }
                    }
                    catch(Exception){warnings.Add("One USB disk association could not be read.");}
                });
            }
            catch(Exception){warnings.Add("Win32 physical USB inventory unavailable.");}
            var volumes=new List<UsbDataVolume>();
            WmiRows(@"root\cimv2","SELECT DeviceID,VolumeName,FileSystem,DriveType,Size,FreeSpace FROM Win32_LogicalDisk",32,row=>{
                string drive=DriveLetter(WmiText(row,"DeviceID"));
                if(drive!=null)
                    volumes.Add(new UsbDataVolume(drive,WmiText(row,"VolumeName"),WmiText(row,"FileSystem"),
                        (int)WmiUnsigned(row,"DriveType"),WmiUnsigned(row,"Size"),WmiUnsigned(row,"FreeSpace"),letters.Contains(drive)));
            });
            return volumes.ToArray();
        }

        private static SortedDictionary<string,string> CaptureBiosRows(List<string> warnings)
        {
            var rows=new SortedDictionary<string,string>(StringComparer.Ordinal);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long chars=0;
            WmiRows(@"root\wmi","SELECT CurrentSetting FROM Lenovo_BiosSetting",4096,row=>{
                string value=WmiText(row,"CurrentSetting");
                int comma=value.IndexOf(',');
                chars+=value.Length;
                if(chars>1000000||value.Length>16384||comma<=0||value.Any(char.IsControl)||
                    !seen.Add(value.Substring(0,comma)))
                    throw new InvalidDataException("Incomplete or ambiguous BIOS setting inventory.");
                rows.Add(value.Substring(0,comma),value);
            });
            if(rows.Count==0)throw new InvalidDataException("No readable Lenovo BIOS settings.");
            return rows;
        }

        private static string SdbmObservation(List<string> warnings)
        {
            string presence=Probe("Lenovo_SystemDeploymentBootMode",warnings);
            if(presence!="Present")return presence;
            try
            {
                var values=new List<string>();
                WmiRows(@"root\wmi","SELECT CurrentSetting FROM Lenovo_SystemDeploymentBootMode",16,
                    row=>values.Add(WmiText(row,"CurrentSetting")));
                if(values.Count==0)return "NoInstance";
                if(values.Count!=1)return "Ambiguous";
                return Mode(values[0]);
            }
            catch(Exception){warnings.Add("SDBM status query failed.");return "Unavailable";}
        }

        private static string SafeInventoryName(string product,string model)
        {
            string input=(product??"")+"-"+(model??"");
            var result=new string(input.Select(c=>(c>='A'&&c<='Z')||(c>='a'&&c<='z')||
                (c>='0'&&c<='9')||c=='.'||c=='_'||c=='-'?c:'_').ToArray()).Trim('_','.','-');
            if(result.Length==0)result="UnknownModel";
            return result.Substring(0,Math.Min(64,result.Length))+"-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+
                "-"+Guid.NewGuid().ToString("N");
        }
        private static void RequirePlainDirectory(string directory)
        {
            for(var current=new DirectoryInfo(directory);current!=null;current=current.Parent)
                if(!current.Exists||(current.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Missing or redirected inventory directory.");
        }
        private static void WriteInventoryFile(string directory,string name,byte[] data)
        {
            RequirePlainDirectory(directory);
            string file=Path.Combine(directory,name);
            using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {stream.Write(data,0,data.Length);stream.Flush(true);}
            if(!File.ReadAllBytes(file).SequenceEqual(data))throw new IOException("Inventory readback mismatch.");
        }
        internal static void WriteInventoryBundle(string directory,IDictionary<string,byte[]> files)
        {
            string parent=Path.GetDirectoryName(directory);
            RequirePlainDirectory(parent);
            if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Inventory directory already exists.");
            Directory.CreateDirectory(directory);
            foreach(string name in new[]{"Current-BIOS-Settings.ini","ModelInfo.json","READ-ME.txt","BIOS.log"})
            {
                byte[] content;
                if(!files.TryGetValue(name,out content)||content==null||content.Length>4*1024*1024)
                    throw new InvalidDataException("Invalid inventory bundle.");
                WriteInventoryFile(directory,name,content);
            }
        }

        private static int ExportInventoryUsb(string requested)
        {
            string local=null;
            try
            {
                if(!IsPe())throw new InvalidOperationException("WinPE required.");
                if(requested!=null&&DriveLetter(requested)==null)throw new ArgumentException("Invalid drive letter.");
                var warnings=new List<string>();
                var cs=Read(@"root\cimv2","Win32_ComputerSystem",warnings,"Manufacturer","Model","SystemFamily");
                var product=Read(@"root\cimv2","Win32_ComputerSystemProduct",warnings,"Version","Name");
                var bios=Read(@"root\cimv2","Win32_BIOS",warnings,"SMBIOSBIOSVersion");
                string maker=Single(cs,0),model=Single(cs,1),family=Single(cs,2),version=Single(bios,0),
                    productVersion=Single(product,0),productName=Single(product,1);
                if(!string.Equals(maker.Trim(),"LENOVO",StringComparison.OrdinalIgnoreCase)||!Known(model)||!Known(version))
                    throw new InvalidDataException("Verified Lenovo model and BIOS version required.");
                var rows=CaptureBiosRows(warnings);
                string state=Single(Read(@"root\wmi","Lenovo_BiosPasswordSettings",warnings,"PasswordState"),0);
                uint mask;
                if(!uint.TryParse(state,NumberStyles.None,CultureInfo.InvariantCulture,out mask))
                {state="Unknown";warnings.Add("PasswordState unavailable; not interpreted as zero.");}
                string sdbm=SdbmObservation(warnings);
                var classes=new SortedSet<string>(StringComparer.Ordinal);
                try
                {
                    WmiRows(@"root\wmi","SELECT * FROM meta_class WHERE __CLASS LIKE 'Lenovo_%'",1024,row=>{
                        string className=WmiText(row,"__CLASS");
                        if(className.StartsWith("Lenovo_",StringComparison.Ordinal)&&className.Length<=128&&!className.Any(char.IsControl))classes.Add(className);
                    });
                }
                catch(Exception){warnings.Add("Lenovo class list incomplete.");}
                var encoding=new UTF8Encoding(false);
                string observed=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);
                string metadata="{\"Approved\":false,\"CapturedUtc\":"+Quote(observed)+
                    ",\"Manufacturer\":"+Quote(maker)+",\"Model\":"+Quote(model)+",\"Product\":"+Quote(productVersion)+
                    ",\"ProductName\":"+Quote(productName)+",\"SystemFamily\":"+Quote(family)+",\"BiosVersion\":"+Quote(version)+
                    ",\"PasswordState\":"+Quote(state)+",\"Sdbm\":"+Quote(sdbm)+",\"SettingsCount\":"+rows.Count.ToString(CultureInfo.InvariantCulture)+
                    ",\"WmiClasses\":["+string.Join(",",classes.Select(Quote))+"]"+
                    ",\"Warnings\":["+string.Join(",",warnings.Select(Quote))+"]}";
                var bundle=new Dictionary<string,byte[]>(StringComparer.Ordinal){
                    {"Current-BIOS-Settings.ini",encoding.GetBytes(string.Join("\r\n",rows.Values)+"\r\n")},
                    {"ModelInfo.json",encoding.GetBytes(metadata+"\r\n")},
                    {"READ-ME.txt",encoding.GetBytes("UNAPPROVED BIOS INVENTORY - FOR ANALYSIS ONLY.\r\nNo firmware write or password test performed. Do not deploy as a profile.\r\n")},
                    {"BIOS.log",encoding.GetBytes(observed+" Read-only BIOS inventory captured. No firmware write.\r\n"+string.Join("\r\n",warnings)+"\r\n")}
                };
                string name=SafeInventoryName(productVersion,model);
                string directory=AuditDirectory(null,AppDomain.CurrentDomain.BaseDirectory,Assembly.GetExecutingAssembly().Location);
                Directory.CreateDirectory(directory);RequirePlainDirectory(directory);
                local=Path.Combine(directory,name);
                WriteInventoryBundle(local,bundle);
                string systemDrive=Environment.GetEnvironmentVariable("SystemDrive");
                var usbWarnings=new List<string>();
                UsbDataVolume[] volumes=DiscoverUsb(usbWarnings);
                var selected=ChooseUsb(volumes,requested,systemDrive);
                if(selected==null)
                {
                    Console.WriteLine("{\"Status\":\"LocalInventoryOnly\",\"LocalDirectory\":"+Quote(local)+
                        ",\"UsbCandidates\":["+string.Join(",",volumes.Where(v=>UsbCandidate(v,systemDrive)).Select(v=>
                            "{\"Drive\":"+Quote(v.Drive)+",\"Label\":"+Quote(v.Label)+",\"ConfirmedUsb\":"+(v.Confirmed?"true":"false")+"}"))+
                        "],\"Message\":\"No unique confirmed USB DATA volume. Specify --drive D: for a listed volume; keep WinPE open.\"}");
                    return 2;
                }
                // Re-enumerate immediately before creating the USB directory.
                var fresh=ChooseUsb(DiscoverUsb(usbWarnings),selected.Drive,systemDrive);
                if(fresh==null||fresh.Confirmed!=selected.Confirmed||fresh.Size!=selected.Size||
                    fresh.Label!=selected.Label||fresh.FileSystem!=selected.FileSystem)
                    throw new IOException("Selected USB volume changed.");
                string usbRoot=fresh.Drive+@"\";
                RequirePlainDirectory(usbRoot);
                string usbParent=Path.Combine(usbRoot,"Lenovo-BIOS-Exports");
                Directory.CreateDirectory(usbParent);RequirePlainDirectory(usbParent);
                string usb=Path.Combine(usbParent,name);
                WriteInventoryBundle(usb,bundle);
                Console.WriteLine(Json(new[]{Pair("Status","InventoryExported"),Pair("LocalDirectory",local),
                    Pair("UsbDirectory",usb),Pair("Scope","Unapproved inventory only. No firmware write or reboot.")}));
                return 0;
            }
            catch(Exception ex)
            {
                Console.WriteLine(Json(new[]{Pair("Status",local==null?"InventoryUnavailable":"LocalInventoryOnly"),
                    Pair("LocalDirectory",local??""),Pair("Error",ex.GetType().Name),
                    Pair("Message","Keep WinPE open; inspect any retained inventory. No firmware write attempted.")}));
                return 2;
            }
        }

        private static void UsbInventorySelfTest(Action<bool> check)
        {
            const ulong size=128UL*1024*1024;
            var usb=new UsbDataVolume("D:","Ventoy","exFAT",3,size,size,true);
            var second=new UsbDataVolume("E:","Other","NTFS",3,size,size,true);
            var removable=new UsbDataVolume("F:","Removable","FAT32",2,size,size,false);
            var internalDisk=new UsbDataVolume("C:","Windows","NTFS",3,size,size,false);
            var efi=new UsbDataVolume("G:","VTOYEFI","FAT32",3,size,size,true);
            var ram=new UsbDataVolume("X:","RAM","NTFS",3,size,size,true);
            check(ChooseUsb(new[]{usb,internalDisk,efi,ram},null,"X:")==usb);
            check(ChooseUsb(new[]{usb,second},null,"X:")==usb);
            check(ChooseUsb(new[]{second,removable},null,"X:")==second);
            check(ChooseUsb(new[]{removable},null,"X:")==null&&ChooseUsb(new[]{removable},"F","X:")==removable);
            check(ChooseUsb(new[]{internalDisk,efi,ram},"C:","X:")==null&&
                ChooseUsb(new[]{internalDisk,efi,ram},"G:","X:")==null&&ChooseUsb(new[]{internalDisk,efi,ram},"X:","X:")==null);
            check(ChooseUsb(new[]{second,new UsbDataVolume("H:","Other2","NTFS",3,size,size,true)},null,"X:")==null);
            check(ChooseUsb(new[]{usb,usb},null,"X:")==null);
            check(ChooseUsb(new[]{usb},"D:","D:")==null);
            string temp=Path.Combine(Path.GetTempPath(),"LBM-UsbInventory-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string dir=Path.Combine(temp,"fixture");
                var data=new Dictionary<string,byte[]>{
                    {"Current-BIOS-Settings.ini",Encoding.UTF8.GetBytes("AfterPowerLoss,Last State\r\n")},
                    {"ModelInfo.json",Encoding.UTF8.GetBytes("{\"Approved\":false}")},
                    {"READ-ME.txt",Encoding.UTF8.GetBytes("Analysis only")},
                    {"BIOS.log",Encoding.UTF8.GetBytes("No write")}
                };
                WriteInventoryBundle(dir,data);
                check(data.All(f=>File.ReadAllBytes(Path.Combine(dir,f.Key)).SequenceEqual(f.Value)));
                bool blocked=false;
                try{WriteInventoryBundle(dir,data);}catch(IOException){blocked=true;}
                check(blocked&&data.All(f=>File.ReadAllBytes(Path.Combine(dir,f.Key)).SequenceEqual(f.Value)));
            }
            finally{Directory.Delete(temp,true);}
        }
    }
}
