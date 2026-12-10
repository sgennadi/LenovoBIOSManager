using System.Runtime.InteropServices;
using System.Security;

namespace LenovoBiosManager.Gui;

internal enum SvpSource { None, Global, ThisComputer, Manual }

// A short-lived copy, never serialized or included in diagnostic messages.
internal sealed class SvpLease:IDisposable
{
    private readonly SecureString secret;
    internal SvpSource Source{get;}
    internal SvpLease(SecureString value,SvpSource source)
    {secret=value.Copy();secret.MakeReadOnly();Source=source;}
    internal string Read()
    {
        nint pointer=Marshal.SecureStringToGlobalAllocUnicode(secret);
        try{return Marshal.PtrToStringUni(pointer,secret.Length)??"";}
        finally{Marshal.ZeroFreeGlobalAllocUnicode(pointer);}
    }
    internal SecureString Copy()=>secret.Copy();
    public void Dispose()=>secret.Dispose();
}

// This process only; device override is for the actual LOCAL Windows machine.
// No remote BIOS writes, command-line passwords, credential files or persistence.
internal static class BiosPasswordSession
{
    private static readonly object Gate=new();
    private static SecureString? global,local;
    private static bool individualRequired;
    internal static bool Supports(string? mode,SecureString secret)
    {
        if(mode is not ("Opcode" or "Legacy")||secret.Length is <1 or >64)return false;
        nint pointer=Marshal.SecureStringToGlobalAllocUnicode(secret);
        try
        {
            for(int i=0;i<secret.Length;i++)
            {
                char c=unchecked((char)Marshal.ReadInt16(pointer,i*2));
                if(!char.IsAsciiLetterOrDigit(c)&&!(mode=="Opcode"&&"!@#$%^&*()-_=+.".Contains(c)))return false;
            }
            return true;
        }
        finally{Marshal.ZeroFreeGlobalAllocUnicode(pointer);}
    }
    internal static string Description
    {
        get{lock(Gate)return "Global SVP: "+(global is null?"not set":"configured")+
            (local is not null?" | Device SVP: override":individualRequired?" | Device SVP: individual required":"");}
    }
    internal static void Set(SecureString value,bool device)
    {
        if(!Supports("Opcode",value))throw new ArgumentException("Unsupported SVP format (ASCII subset, 1-64 characters).");
        lock(Gate)
        {
            var copy=value.Copy();copy.MakeReadOnly();
            if(device){local?.Dispose();local=copy;}
            else{global?.Dispose();global=copy;individualRequired=false;}
        }
    }
    internal static void Clear(bool device)
    {
        lock(Gate)
        {
            if(device){local?.Dispose();local=null;}
            else{global?.Dispose();global=null;}
        }
    }
    internal static void ClearAll()
    {
        lock(Gate){global?.Dispose();local?.Dispose();global=local=null;individualRequired=false;}
    }
    // Do not silently try the global password again on this device, even if
    // an individual override failed. Other global session users are unchanged.
    internal static void RequireIndividual()
    {
        lock(Gate){local?.Dispose();local=null;individualRequired=true;}
    }
    internal static SvpSource Source(string? mode)
    {
        lock(Gate)
        {
            if(local is not null)return Supports(mode,local)?SvpSource.ThisComputer:SvpSource.None;
            return !individualRequired&&global is not null&&Supports(mode,global)?SvpSource.Global:SvpSource.None;
        }
    }
    internal static SvpLease? Acquire(string? mode)
    {
        lock(Gate)
        {
            return Source(mode) switch
            {
                SvpSource.ThisComputer=>new(local!,SvpSource.ThisComputer),
                SvpSource.Global=>new(global!,SvpSource.Global),
                _=>null
            };
        }
    }
    internal static void RememberManual(SvpLease selected)
    {
        if(selected.Source!=SvpSource.Manual)return;
        using var copy=selected.Copy();
        Set(copy,true);
    }
}
