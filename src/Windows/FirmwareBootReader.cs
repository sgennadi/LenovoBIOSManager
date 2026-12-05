using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

// Read only: this class contains no firmware or BCD write API.
public static class FirmwareBootReader
{
    private const string EfiGlobal = "{8BE4DF61-93CA-11D2-AA0D-00E098032B8C}";
    private const int ErrorVariableNotFound=203;
    private const int ErrorInsufficientBuffer=122;
    private static readonly object Gate=new();

    public static FirmwareBootInventory Read()
    {
        if(!Native.GetFirmwareType(out uint type))
            return Empty("Unknown","Unavailable",new Win32Exception(Marshal.GetLastPInvokeError()).Message);
        if(type!=2) return Empty(type==1?"Legacy BIOS":"Unknown","Unsupported","Windows is not booted in UEFI mode.");
        if(!WmiProvider.IsAdministrator()) return Empty("UEFI","Elevation required","Run as administrator to read UEFI variables.");
        lock(Gate)
        {
            try
            {
                using var privilege=new FirmwarePrivilege();
                return ReadVariables();
            }
            catch(Exception ex) { return Empty("UEFI","Unavailable",$"{ex.GetType().Name}: {ex.Message}"); }
        }
    }
    private static FirmwareBootInventory Empty(string type,string access,string note) =>
        new(type,access,[],null,null,null,null,[],[note]);
    private static FirmwareBootInventory ReadVariables()
    {
        var warnings=new List<string>();
        T Observe<T>(string name,Func<byte[],T> parse,T fallback,bool required=false)
        {
            try
            {
                byte[]? value=ReadVariable(name);
                if(value is null)
                {
                    if(required) warnings.Add(name+": not reported.");
                    return fallback;
                }
                return parse(value);
            }
            catch(Exception ex) {warnings.Add($"{name}: {ex.Message}");return fallback;}
        }
        var order=Observe("BootOrder",a=>EfiBootCodec.ParseOrder(a),Array.Empty<ushort>(),true);
        ushort? current=Observe<ushort?>("BootCurrent",a=>EfiBootCodec.ParseNumber(a),null);
        ushort? next=Observe<ushort?>("BootNext",a=>EfiBootCodec.ParseNumber(a),null);
        bool? secure=Observe<bool?>("SecureBoot",a=>EfiBootCodec.ParseFlag(a),null);
        bool? setup=Observe<bool?>("SetupMode",a=>EfiBootCodec.ParseFlag(a),null);
        var ids=order.Concat(current is ushort c?new[]{c}:Array.Empty<ushort>())
            .Concat(next is ushort n?new[]{n}:Array.Empty<ushort>()).Distinct().ToArray();
        var entries=new List<FirmwareBootEntry>();
        foreach(var id in ids)
        {
            string name=$"Boot{id:X4}";
            var fallback=new FirmwareBootEntry(id,"(unavailable)",0,[],false,"Variable could not be read.");
            var entry=Observe(name,a=>EfiBootCodec.ParseOption(id,a),fallback,true);
            entries.Add(entry);
            if(!entry.Valid) warnings.Add($"{name}: {entry.Note}");
        }
        return new("UEFI",order.Length>0?"Read only":"Partial / unavailable",order,current,next,secure,setup,entries.ToArray(),warnings.ToArray());
    }
    private static byte[]? ReadVariable(string name)
    {
        for(int capacity=4096;capacity<=1048576;capacity*=2)
        {
            var buffer=new byte[capacity];
            uint count=Native.GetFirmwareEnvironmentVariableExW(name,EfiGlobal,buffer,(uint)buffer.Length,out _);
            int error=Marshal.GetLastPInvokeError();
            if(count>0)
            {
                if(count>buffer.Length) throw new InvalidDataException("Firmware returned invalid byte count.");
                return buffer.AsSpan(0,(int)count).ToArray();
            }
            if(error==ErrorVariableNotFound) return null;
            if(error==ErrorInsufficientBuffer) continue;
            throw new Win32Exception(error);
        }
        throw new InvalidDataException("UEFI variable exceeds the 1 MiB read limit.");
    }

    // Preserve the original token privilege state; never change local security policy.
    private sealed class FirmwarePrivilege : IDisposable
    {
        private readonly SafeAccessTokenHandle token;
        private Native.TokenPrivileges previous;
        private bool restored;
        public FirmwarePrivilege()
        {
            if(!Native.OpenProcessToken(Native.GetCurrentProcess(),0x20|0x8,out token))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                if(!Native.LookupPrivilegeValueW(null,"SeSystemEnvironmentPrivilege",out var luid))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                var request=new Native.TokenPrivileges { Count=1,Luid=luid,Attributes=2 };
                bool ok=Native.AdjustTokenPrivileges(token,false,ref request,(uint)Marshal.SizeOf<Native.TokenPrivileges>(),out previous,out _);
                int error=Marshal.GetLastPInvokeError();
                if(!ok||error!=0)
                {
                    if(ok&&previous.Count!=0) Native.RestoreTokenPrivileges(token,false,ref previous,0,IntPtr.Zero,IntPtr.Zero);
                    throw new Win32Exception(error);
                }
            }
            catch {token.Dispose();throw;}
        }
        public void Dispose()
        {
            if(restored)return;
            restored=true;
            try
            {
                if(previous.Count!=0)
                {
                    bool ok=Native.RestoreTokenPrivileges(token,false,ref previous,0,IntPtr.Zero,IntPtr.Zero);
                    int error=Marshal.GetLastPInvokeError();
                    if(!ok||error!=0) throw new Win32Exception(error,"Could not restore process token privilege state.");
                }
            }
            finally{token.Dispose();}
        }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Luid { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }
        [DllImport("kernel32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFirmwareType(out uint type);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        internal static extern uint GetFirmwareEnvironmentVariableExW(string name,string guid,[Out] byte[] buffer,uint size,out uint attributes);
        [DllImport("kernel32.dll")]
        internal static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(IntPtr process,uint access,out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool LookupPrivilegeValueW(string? system,string name,out Luid luid);
        [DllImport("advapi32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token,[MarshalAs(UnmanagedType.Bool)] bool disableAll,ref TokenPrivileges state,uint size,out TokenPrivileges previous,out uint returned);
        [DllImport("advapi32.dll",EntryPoint="AdjustTokenPrivileges",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool RestoreTokenPrivileges(SafeAccessTokenHandle token,[MarshalAs(UnmanagedType.Bool)] bool disableAll,ref TokenPrivileges state,uint size,IntPtr previous,IntPtr returned);
    }
}
