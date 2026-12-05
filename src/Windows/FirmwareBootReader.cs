using System.Buffers.Binary;
using System.ComponentModel;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

// UEFI inventory plus narrowly scoped BootNext operations. No BootOrder/Boot#### writes.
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
    private static byte[]? ReadVariable(string name)=>ReadVariable(name,out _);
    private static byte[]? ReadVariable(string name,out uint attributes)
    {
        attributes=0;
        for(int capacity=4096;capacity<=1048576;capacity*=2)
        {
            var buffer=new byte[capacity];
            uint count=Native.GetFirmwareEnvironmentVariableExW(name,EfiGlobal,buffer,(uint)buffer.Length,out attributes);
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

    public static BootChangeResult Schedule(ushort target,bool recoveryReady) =>
        Change(target,false,recoveryReady);
    public static BootChangeResult Cancel(ushort expected) => Change(expected,true,false);

    private static BootChangeResult Change(ushort target,bool cancel,bool recoveryReady)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Run as administrator.");
        if(!Native.GetFirmwareType(out uint type)||type!=2)return new("Blocked","UEFI Windows required.");
        using var mutex=new Mutex(false,@"Global\LenovoBiosManager_BootNext_Write");
        bool owned=false;
        string? backup=null;
        bool attempted=false;
        try
        {
            try {owned=mutex.WaitOne(TimeSpan.Zero);}
            catch(AbandonedMutexException){owned=true;return new("Blocked","Prior BootNext operation interrupted; inspect firmware before retrying.");}
            if(!owned)return new("Blocked","Another BootNext operation is running.");
            lock(Gate)
            {
                var protection=cancel?VolumeProtection.Unknown:BitLockerStatus.ReadSystemVolume();
                using var privilege=new FirmwarePrivilege();
                var report=ReadVariables();
                byte[]? previous=ReadVariable("BootNext",out uint previousAttributes);
                ushort? actual=previous is null?null:EfiBootCodec.ParseNumber(previous);
                if(actual!=report.BootNext)return new("Blocked","BootNext changed during inspection; rescan.");
                string? reason=cancel
                    ? BootNextPolicy.ValidateCancel(actual,previousAttributes,target)
                    : BootNextPolicy.ValidateSchedule(report,target,protection,recoveryReady);
                if(reason is not null)return new("Blocked",reason);
                byte[] order=ReadVariable("BootOrder",out uint orderAttributes)
                    ??throw new InvalidDataException("BootOrder unavailable.");
                if(orderAttributes!=7u || !EfiBootCodec.ParseOrder(order).SequenceEqual(report.BootOrder))
                    return new("Blocked","BootOrder changed or has unexpected attributes.");
                string entryName=$"Boot{target:X4}";
                byte[]? entry=null;
                if(!cancel)
                {
                    entry=ReadVariable(entryName,out uint entryAttributes);
                    if(entry is null||entryAttributes!=7u)return new("Blocked","Target option unavailable or unexpected variable attributes.");
                    var fresh=EfiBootCodec.ParseOption(target,entry);
                    var seen=report.Entries.Single(e=>e.Number==target);
                    if(!fresh.Valid||fresh.Attributes!=seen.Attributes||fresh.Description!=seen.Description||
                        !fresh.PathKinds.SequenceEqual(seen.PathKinds))
                        return new("Blocked","Target boot option changed; rescan.");
                }
                string dir=Path.Combine(WmiProvider.BackupDirectory,"Boot");
                Directory.CreateDirectory(dir);
                backup=Path.Combine(dir,$"bootnext-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                using(var stream=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(stream,new{Operation=cancel?"Cancel":"Schedule",Target=$"Boot{target:X4}",
                        CapturedAt=DateTimeOffset.UtcNow,Inventory=report,BitLocker=protection.ToString()},Codec.Json);
                    stream.Flush(true);
                }
                // Compare again after creating the diagnostic backup. The firmware API
                // has no compare-and-swap operation; external writers cannot be excluded.
                byte[]? last=ReadVariable("BootNext",out uint lastAttrs);
                byte[]? lastOrder=ReadVariable("BootOrder",out uint lastOrderAttrs);
                if(!Equal(previous,last)||lastAttrs!=previousAttributes||
                    !Equal(order,lastOrder)||lastOrderAttrs!=orderAttributes)
                    return new("Blocked","Boot variables changed during preparation.",backup);
                if(!cancel)
                {
                    byte[]? lastEntry=ReadVariable(entryName,out uint lastEntryAttrs);
                    if(!Equal(entry,lastEntry)||lastEntryAttrs!=7u)
                        return new("Blocked","Target boot option changed during preparation.",backup);
                }
                byte[]? bytes=cancel?null:new byte[2];
                if(bytes is not null)BinaryPrimitives.WriteUInt16LittleEndian(bytes,target);
                attempted=true;
                // Only BootNext is ever written. Deletion is zero-size with ordinary
                // NV|BS|RT attributes; authenticated/append attributes are rejected.
                bool ok=Native.SetFirmwareEnvironmentVariableExW("BootNext",EfiGlobal,bytes,
                    (uint)(bytes?.Length??0),7u);
                int error=Marshal.GetLastPInvokeError();
                if(!ok)return new("UnknownWriteState",$"Firmware rejected operation (Win32 {error}); rescan before retrying.",backup);
                byte[]? observed=ReadVariable("BootNext",out uint observedAttrs);
                byte[]? observedOrder=ReadVariable("BootOrder",out uint observedOrderAttrs);
                if(!Equal(bytes,observed)||(!cancel&&observedAttrs!=7u)||
                    !Equal(order,observedOrder)||observedOrderAttrs!=orderAttributes)
                    return new("UnknownWriteState","Readback mismatch; inspect BootNext and BootOrder. No automatic retry or rollback.",backup);
                return new(cancel?"Cancelled":"Scheduled",
                    cancel?"BootNext deletion verified. BootOrder unchanged."
                        :$"BootNext=Boot{target:X4} verified. BootOrder unchanged. Restart manually when ready; boot success is not guaranteed.",backup);
            }
        }
        catch(Exception ex)
        {
            return new(attempted?"UnknownWriteState":"Blocked",
                $"{ex.GetType().Name}: {ex.Message}. Rescan before retrying.",backup);
        }
        finally{if(owned)mutex.ReleaseMutex();}
    }
    private static bool Equal(byte[]? first,byte[]? second)=>
        first is null?second is null:second is not null&&first.AsSpan().SequenceEqual(second);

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
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetFirmwareEnvironmentVariableExW(string name,string guid,[In] byte[]? value,uint size,uint attributes);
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
