using System.IO.Compression;
using System.Security.Cryptography;

namespace LenovoBiosManager.Core;

public sealed record ApplicationPackageFile(string Name,long Bytes,string Sha256);
public sealed record ApplicationPackageReport(string Status,string Version,string PackageSha256,
    ApplicationPackageFile[] Files,string? Directory=null)
{
    public string Scope=>"Verified archive bytes and fixed package layout; not code signing, execution or firmware authorization.";
}

public static class ApplicationPackage
{
    private static readonly string[] Required=["GUI/LenovoBIOSManager.exe","CLI/LenovoBIOSManager.Cli.exe",
        "CLI/WinPE/LenovoBIOSManager.WinPE.exe","README.md","LICENSE"];
    private const string Optional="CLI/WinPE/LenovoBIOSManager.WinPE.exe.config";
    public const long MaxExpanded=2L*1024*1024*1024;

    // Verify the exact extracted tree against an independently reviewed ZIP.
    // Caller must establish filesystem trust before invoking this method.
    public static void VerifyExtracted(string directory,ApplicationPackageReport expected,CancellationToken token=default)
    {
        var paths=expected.Files.ToDictionary(f=>f.Name,StringComparer.Ordinal);
        if(paths.Count is <5 or >6||Required.Any(x=>!paths.ContainsKey(x))||
            paths.Keys.Any(x=>!Required.Contains(x,StringComparer.Ordinal)&&x!=Optional))
            throw new InvalidDataException("Invalid expected application tree.");
        var remaining=paths.Keys.ToHashSet(StringComparer.Ordinal);
        var directories=new HashSet<string>(["GUI","CLI","CLI/WinPE"],StringComparer.Ordinal);
        void Visit(string folder,string prefix)
        {
            token.ThrowIfCancellationRequested();
            var info=new DirectoryInfo(folder);
            if(!info.Exists||(info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("Missing or redirected version directory.");
            foreach(var entry in info.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                string name=prefix+entry.Name;
                if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Encrypted))!=0)
                    throw new InvalidDataException("Unexpected redirected or unavailable version entry.");
                if(entry is DirectoryInfo)
                {
                    if(!directories.Remove(name))throw new InvalidDataException("Unexpected version directory: "+name);
                    Visit(entry.FullName,name+"/");continue;
                }
                if(!remaining.Remove(name)||!paths.TryGetValue(name,out var file))
                    throw new InvalidDataException("Unexpected version file: "+name);
                using var input=new FileStream(entry.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=file.Bytes||input.Length is <=0 or >ApplicationUpdates.MaxAssetBytes)
                    throw new InvalidDataException("Version file size mismatch: "+name);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[1024*1024];int count;long length=0;
                while((count=input.Read(buffer,0,buffer.Length))!=0)
                {token.ThrowIfCancellationRequested();length+=count;hash.AppendData(buffer,0,count);}
                if(length!=file.Bytes||!Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256,StringComparison.Ordinal))
                    throw new InvalidDataException("Version file digest mismatch: "+name);
            }
        }
        Visit(directory,"");
        if(remaining.Count!=0||directories.Count!=0)throw new InvalidDataException("Incomplete installed version.");
    }

    // Stream must stay exclusively protected from writes for the whole review
    // or extraction. The caller supplies an empty, trusted staging directory.
    public static ApplicationPackageReport Inspect(Stream archive,string version,string approvedDigest,
        string? staging=null,CancellationToken token=default)
    {
        if(!ApplicationUpdates.ValidVersion(version)||!WimReadiness.IsSha256(approvedDigest)||
            !archive.CanRead||!archive.CanSeek||archive.Length is <=0 or >ApplicationUpdates.MaxAssetBytes)
            throw new InvalidDataException("Valid version, approved SHA-256 and bounded seekable ZIP required.");
        archive.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];int n;
        while((n=archive.Read(buffer,0,buffer.Length))!=0)
        {token.ThrowIfCancellationRequested();hash.AppendData(buffer,0,n);}
        string digest=Convert.ToHexString(hash.GetHashAndReset());
        if(!digest.Equals(approvedDigest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP differs from independently approved digest.");
        archive.Position=0;
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        if(zip.Entries.Count is <5 or >6)throw new InvalidDataException("Unexpected package file count.");
        var found=new HashSet<string>(StringComparer.Ordinal);long total=0;
        foreach(var e in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            // Exact names; no directory entries, traversal, alternate streams,
            // case collisions, extra binaries or ZIP symlinks.
            int attrs=e.ExternalAttributes;
            int unixType=(attrs>>16)&0xf000;
            if(!(Required.Contains(e.FullName,StringComparer.Ordinal)||e.FullName==Optional)||
                !found.Add(e.FullName)||unixType is not (0 or 0x8000)||
                (attrs&(int)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
                e.Length<=0||e.Length>ApplicationUpdates.MaxAssetBytes||
                (total+=e.Length)>MaxExpanded)
                throw new InvalidDataException("Unexpected, duplicate, redirected or oversized package entry.");
        }
        if(Required.Any(x=>!found.Contains(x)))throw new InvalidDataException("Required package files missing.");
        if(staging is not null)
        {
            var root=new DirectoryInfo(staging);
            if(!root.Exists||(root.Attributes&FileAttributes.ReparsePoint)!=0||root.EnumerateFileSystemInfos().Any())
                throw new InvalidDataException("An existing empty trusted staging directory is required.");
        }
        var files=new List<ApplicationPackageFile>();
        foreach(var e in zip.Entries.OrderBy(x=>x.FullName,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            using var input=e.Open();
            string? path=staging is null?null:Path.Combine(staging,e.FullName.Replace('/',Path.DirectorySeparatorChar));
            if(path is not null)Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output=path is null?null:new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var fileHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length=0;
            while((n=input.Read(buffer,0,buffer.Length))!=0)
            {
                token.ThrowIfCancellationRequested();length+=n;
                if(length>e.Length)throw new InvalidDataException("Expanded entry exceeds declared size.");
                fileHash.AppendData(buffer,0,n);output?.Write(buffer,0,n);
            }
            if(length!=e.Length)throw new InvalidDataException("Truncated archive entry.");
            output?.Flush(true);
            files.Add(new(e.FullName,length,Convert.ToHexString(fileHash.GetHashAndReset())));
        }
        token.ThrowIfCancellationRequested();
        return new(staging is null?"VerifiedPackage":"StagedForReview",version,digest,files.ToArray(),staging);
    }
}
