using System.Buffers.Binary;

namespace LenovoBiosManager.Core;

public static class WinPeIsoPolicy
{
    public const long MaxMediaBytes=4L*1024*1024*1024;
    public static readonly string[] RequiredFiles=["bootmgr","bootmgr.efi","boot/bcd","boot/boot.sdi",
        "efi/boot/bootx64.efi","sources/boot.wim"];

    public static string[] Arguments()=>
        ["-m","-o","-h","-u2","-udfver102","-lLENOVO_WINPE",
         "-bootdata:2#p0,e,betfsboot.com#pEF,e,befisys.bin","Media","LenovoBIOSManager-WinPE.iso"];

    public static bool ValidBatchPath(string path)=>
        path.Length is >=4 and <=220&&char.IsAsciiLetter(path[0])&&path[1]==':'&&path[2]=='\\'&&
        path[3..].All(c=>char.IsAsciiLetterOrDigit(c)||c is '\\' or ' ' or '.' or '_' or '-' or '(' or ')');

    public static bool IsBootExLoader(string path)=>new[]{"bootmgr.efi","efi/boot/bootx64.efi",
        "efi/microsoft/boot/bootmgfw.efi"}.Contains(path,StringComparer.OrdinalIgnoreCase);

    // DandISetEnv can change the working directory. Capture the location
    // of the generated wrapper first and restore it before running ADK.
    public static string AdkBatch(string environment,string command)
    {
        if(!ValidBatchPath(environment)||!environment.EndsWith(@"\DandISetEnv.bat",StringComparison.OrdinalIgnoreCase)||
            string.IsNullOrWhiteSpace(command)||command.Any(char.IsControl))
            throw new ArgumentException("Trusted ADK environment and one fixed command required.");
        return "@echo off\r\nsetlocal EnableExtensions DisableDelayedExpansion\r\n"+
            "set \"LBM_WORK=%~dp0\"\r\ncall \""+environment+"\"\r\n"+
            "if errorlevel 1 exit /b 1\r\ncd /d \"%LBM_WORK%\"\r\n"+
            "if errorlevel 1 exit /b 1\r\n"+command+"\r\nexit /b %errorlevel%\r\n";
    }

    public static string BootExCommand(string script,string work,string iso)
    {
        if(!ValidBatchPath(script)||!ValidBatchPath(work)||!ValidBatchPath(iso)||
            !script.EndsWith(@"\MakeWinPEMedia.cmd",StringComparison.OrdinalIgnoreCase)||
            !iso.EndsWith(".iso",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Trusted ADK script and private ISO paths required.");
        return $"call \"{script}\" /ISO /F \"{work}\" \"{iso}\" /bootex";
    }

    public static bool ValidMediaPath(string relative)=>
        !string.IsNullOrWhiteSpace(relative)&&relative.Length<=200&&!relative.Contains('\\')&&
        relative.Split('/').All(p=>p.Length is >0 and <=128&&p!="."&&p!=".."&&
            !p.EndsWith('.')&&!p.EndsWith(' ')&&p.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_' or ' '));

    // El Torito catalog structural check, not proof of firmware boot success.
    public static bool HasDualBootCatalog(Stream stream)
    {
        const int sector=2048;
        if(!stream.CanRead||!stream.CanSeek||stream.Length<32L*sector)return false;
        byte[] data=new byte[sector];uint catalog=0;
        void Read(long pos){stream.Position=pos;stream.ReadExactly(data);}
        for(int lba=16;lba<64&&((long)lba+1)*sector<=stream.Length;lba++)
        {
            Read((long)lba*sector);
            if(!data.AsSpan(1,5).SequenceEqual("CD001"u8))continue;
            if(data[0]==255)break;
            if(data[0]==0&&data.AsSpan(7,23).SequenceEqual("EL TORITO SPECIFICATION"u8))
            {
                if(catalog!=0)return false;
                catalog=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(71,4));
            }
        }
        if(catalog==0||((long)catalog+1)*sector>stream.Length)return false;
        Read((long)catalog*sector);
        int sum=0;
        for(int i=0;i<32;i+=2)sum+=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i,2));
        if(data[0]!=1||data[1]!=0||data[30]!=0x55||data[31]!=0xAA||(sum&0xffff)!=0)return false;
        bool ValidEntry(int offset)
        {
            if(offset+32>data.Length||data[offset]!=0x88||data[offset+1]!=0)return false;
            uint lba=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset+8,4));
            int count=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset+6,2));
            return lba>0&&count>0&&(long)lba*sector+(long)count*512<=stream.Length;
        }
        if(!ValidEntry(32))return false;
        bool efi=false;
        for(int offset=64;offset+32<=data.Length;)
        {
            int marker=data[offset];
            if(marker is not (0x90 or 0x91))return false;
            int count=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset+2,2));
            if(count<1||count>(data.Length-offset-32)/32)return false;
            for(int n=1;n<=count;n++)
                if(data[offset+1]==0xef&&ValidEntry(offset+n*32))efi=true;
            if(marker==0x91)return efi;
            offset+=(count+1)*32;
        }
        return false;
    }
}
