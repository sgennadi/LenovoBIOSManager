using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareSignatureReport(string Status,string Message,string? File=null,
    string? Sha256=null,bool? ExpectedHashMatches=null,string? TrustResult=null,
    string? Signer=null,string? Issuer=null,string? CertificateSha256=null);

public static class FirmwareSignature
{
    public static FirmwareSignatureReport Inspect(string path,string? expectedHash=null)
    {
        try
        {
            if(expectedHash is not null&&!WimReadiness.IsSha256(expectedHash))
                return new("Blocked","Expected SHA-256 must contain 64 hexadecimal digits.");
            path=Path.GetFullPath(path);
            string? root=Path.GetPathRoot(path);
            var file=new FileInfo(path);
            if(!Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)||
                root is null||root.Length!=3||root[1]!=':'||new DriveInfo(root).DriveType!=DriveType.Fixed||
                !file.Exists||(file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                return new("Blocked","Local fixed-drive EXE required.");
            for(DirectoryInfo? dir=file.Directory;dir is not null;dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)
                    return new("Blocked","Reparse-point path rejected.");
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length is <=0 or >2147483648L)
                return new("Blocked","Package outside the 2 GiB inspection limit.");
            string digest=Convert.ToHexString(SHA256.HashData(stream));
            bool? matches=expectedHash is null?null:digest.Equals(expectedHash,StringComparison.OrdinalIgnoreCase);
            if(matches==false)return new("HashMismatch","Package differs from supplied trusted digest.",path,digest,false);
            stream.Position=0;
            var trust=Verify(path,stream.SafeFileHandle.DangerousGetHandle());
            stream.Position=0;
            if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest,StringComparison.Ordinal))
                return new("Unavailable","Package bytes changed during verification.",path,digest,matches);
            string code=$"0x{unchecked((uint)trust.Code):X8}";
            if(trust.Code!=0)return new("NotTrusted","Windows did not establish Authenticode trust. Signature, certificate or policy verification may have failed.",path,digest,matches,code);
            if(trust.Subject is null||trust.CertificateHash is null)
                return new("SignerUnavailable","Windows returned success but the verified signer identity is unavailable. Review required.",path,digest,matches,code);
            return new("TrustedSignature","Windows accepted the signature. Independently verify Lenovo publisher identity, provenance, exact machine compatibility and release notes. Not authorization to flash.",path,digest,matches,code,trust.Subject,trust.Issuer,trust.CertificateHash);
        }
        catch(Exception ex){return new("Unavailable",$"{ex.GetType().Name}: {ex.Message}");}
    }
    private sealed record Trust(int Code,string? Subject=null,string? Issuer=null,string? CertificateHash=null);
    private static Trust Verify(string path,IntPtr handle)
    {
        IntPtr pathPtr=IntPtr.Zero,filePtr=IntPtr.Zero;
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var data=new Native.TrustData{Size=(uint)Marshal.SizeOf<Native.TrustData>(),
            UiChoice=2,RevocationChecks=1,UnionChoice=1,StateAction=1,
            ProviderFlags=0x80|0x2000|0x4000};
        try
        {
            pathPtr=Marshal.StringToCoTaskMemUni(path);
            var info=new Native.FileInfo{Size=(uint)Marshal.SizeOf<Native.FileInfo>(),Path=pathPtr,File=handle};
            filePtr=Marshal.AllocHGlobal(Marshal.SizeOf<Native.FileInfo>());
            Marshal.StructureToPtr(info,filePtr,false);data.FileInfo=filePtr;
            int code=Native.WinVerifyTrust(new IntPtr(-1),ref action,ref data);
            if(code!=0)return new(code);
            IntPtr provider=Native.WTHelperProvDataFromStateData(data.State);
            if(provider==IntPtr.Zero)return new(code);
            IntPtr signer=Native.WTHelperGetProvSignerFromChain(provider,0,false,0);
            if(signer==IntPtr.Zero)return new(code);
            IntPtr cert=Native.WTHelperGetProvCertFromChain(signer,0);
            if(cert==IntPtr.Zero)return new(code);
            var prefix=Marshal.PtrToStructure<Native.ProviderCertPrefix>(cert);
            if(prefix.Size<(uint)Marshal.SizeOf<Native.ProviderCertPrefix>()||prefix.Cert==IntPtr.Zero)return new(code);
            var context=Marshal.PtrToStructure<Native.CertContext>(prefix.Cert);
            if(context.Bytes==0||context.Bytes>1048576||context.Encoded==IntPtr.Zero)return new(code);
            byte[] encoded=new byte[(int)context.Bytes];
            Marshal.Copy(context.Encoded,encoded,0,encoded.Length);
            using var certificate=X509CertificateLoader.LoadCertificate(encoded);
            return new(code,certificate.Subject,certificate.Issuer,Convert.ToHexString(SHA256.HashData(encoded)));
        }
        finally
        {
            try
            {
                if(data.State!=IntPtr.Zero)
                {
                    data.StateAction=2;
                    _=Native.WinVerifyTrust(new IntPtr(-1),ref action,ref data);
                }
            }
            finally
            {
                if(filePtr!=IntPtr.Zero)Marshal.FreeHGlobal(filePtr);
                if(pathPtr!=IntPtr.Zero)Marshal.FreeCoTaskMem(pathPtr);
            }
        }
    }
    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct FileInfo{public uint Size;public IntPtr Path,File,KnownSubject;}
        [StructLayout(LayoutKind.Sequential)]
        internal struct TrustData
        {
            public uint Size;
            public IntPtr PolicyCallbackData,SipClientData;
            public uint UiChoice,RevocationChecks,UnionChoice;
            public IntPtr FileInfo;
            public uint StateAction;
            public IntPtr State,UrlReference;
            public uint ProviderFlags,UiContext;
            public IntPtr SignatureSettings;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct ProviderCertPrefix{public uint Size;public IntPtr Cert;}
        [StructLayout(LayoutKind.Sequential)]
        internal struct CertContext{public uint Encoding;public IntPtr Encoded;public uint Bytes;public IntPtr Info,Store;}
        [DllImport("wintrust.dll",ExactSpelling=true)]
        internal static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        internal static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        internal static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider,uint index,[MarshalAs(UnmanagedType.Bool)]bool counter,uint counterIndex);
        [DllImport("wintrust.dll",ExactSpelling=true)]
        internal static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);
    }
}
