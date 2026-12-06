namespace LenovoBiosManager.Core;

public sealed record SilentPayloadFile(string Path,long Bytes,string Sha256);
public sealed record FirmwareSilentPlan(int Schema,string Adapter,string MachineType,string InstalledBios,
    string PackageId,string TargetVersion,string ReviewSha256,string PackageSha256,string SignerSha256,
    SilentPayloadFile[] Files);
public sealed record SilentCommand(string Family,string FileName,string[] Arguments,bool IsScript);

public static class FirmwareSilentPolicy
{
    public static SilentCommand Command(string adapter)=>adapter switch
    {
        "ThinkPad-WINUPTP"=>new("ThinkPad","WINUPTP.exe",["-s"],false),
        "ThinkPad-WINUPTP64"=>new("ThinkPad","WINUPTP64.exe",["-s"],false),
        "ThinkCentre-Flash-SCCM"=>new("ThinkCentre","Flash.cmd",["/quiet","/sccm"],true),
        "ThinkCentre-Flash64-SCCM"=>new("ThinkCentre","Flash64.cmd",["/quiet","/sccm"],true),
        "ThinkStation-Flash-SCCM"=>new("ThinkStation","Flash.cmd",["/quiet","/sccm"],true),
        "ThinkStation-Flashx64-SCCM"=>new("ThinkStation","Flashx64.cmd",["/quiet","/sccm"],true),
        _=>throw new InvalidDataException("No supported, explicitly reviewed silent adapter. No interactive fallback.")
    };

    // Only for a vendor wrapper whose exact release documentation has been
    // independently reviewed as supporting extract-only mode.
    public static string[] ExtractArguments(string payload)
    {
        if(string.IsNullOrWhiteSpace(payload)||payload.Length>240||payload.Any(char.IsControl)||
            payload.Contains('"')||payload.Contains('%')||payload.Contains('!')||
            payload.Length<4||!char.IsAsciiLetter(payload[0])||payload[1]!=':'||payload[2]!='\\'||
            !payload.EndsWith(@"\Payload",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A local Payload directory is required.");
        return ["/VERYSILENT","/EXTRACT=YES","/NORESTART","/DIR="+payload];
    }

    public static string? Family(string? product,string? family)
    {
        string identity=$"{product} {family}";
        var known=new[]{"ThinkPad","ThinkCentre","ThinkStation"}
            .Where(x=>identity.Contains(x,StringComparison.OrdinalIgnoreCase)).ToArray();
        return known.Length==1&&!identity.Contains("IdeaPad",StringComparison.OrdinalIgnoreCase)?known[0]:null;
    }

    public static bool ValidRelativePath(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||path.Length>512||path.Contains('\\'))return false;
        var parts=path.Split('/');
        return parts.All(p=>p.Length is >0 and <=128&&p!="."&&p!=".."&&
            !p.EndsWith('.')&&!p.EndsWith(' ')&&p.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-' or ' ')&&
            !new[]{"CON","PRN","AUX","NUL","COM0","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
                "LPT0","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"}
                .Contains(p.Split('.')[0],StringComparer.OrdinalIgnoreCase));
    }

    public static void Validate(FirmwareSilentPlan plan)
    {
        var command=Command(plan.Adapter);
        if(plan.Schema!=1||plan.MachineType is not {Length:4}||
            FirmwareCatalog.MachineType(plan.MachineType)!=plan.MachineType||
            string.IsNullOrWhiteSpace(plan.InstalledBios)||plan.InstalledBios=="Unknown"||
            string.IsNullOrWhiteSpace(plan.PackageId)||string.IsNullOrWhiteSpace(plan.TargetVersion)||
            !WimReadiness.IsSha256(plan.ReviewSha256)||!WimReadiness.IsSha256(plan.PackageSha256)||
            !WimReadiness.IsSha256(plan.SignerSha256)||plan.Files is null||plan.Files.Length is <1 or >4096||
            plan.Files.Any(f=>f is null||!ValidRelativePath(f.Path)||f.Bytes<0||f.Bytes>FirmwareDownloadPolicy.MaxPackageBytes||
                !WimReadiness.IsSha256(f.Sha256))||
            plan.Files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Files.Length||
            plan.Files.Sum(f=>f.Bytes)>4L*1024*1024*1024||
            !plan.Files.Any(f=>f.Path.Equals(command.FileName,StringComparison.OrdinalIgnoreCase)&&f.Bytes>0))
            throw new InvalidDataException("Invalid silent manifest or missing fixed vendor entry point.");
    }

    public static bool SameFiles(SilentPayloadFile[] expected,SilentPayloadFile[] actual)=>
        expected.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).SequenceEqual(
            actual.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase));

    public static string? BlockReason(FirmwareSilentPlan plan,FirmwareCatalogReport recorded,
        FirmwareCandidate selected,FirmwareCatalogReport fresh,FirmwareReadinessReport readiness,Inventory inventory)
    {
        Validate(plan);
        var command=Command(plan.Adapter);
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||inventory.PasswordState!=0||
            Family(inventory.ProductName,inventory.SystemFamily)!=command.Family||
            FirmwareCatalog.MachineType(inventory.Model)!=plan.MachineType||inventory.BiosVersion!=plan.InstalledBios)
            return "Local model, installed BIOS or password-free authentication state differs from the approved silent plan.";
        if(recorded.MachineType!=plan.MachineType||recorded.InstalledBios!=plan.InstalledBios||
            selected.Id!=plan.PackageId||selected.Version!=plan.TargetVersion)
            return "Reviewed catalog does not match the exact approved package.";
        // The prior interactive policy infers only desktop KT revision hints.
        // For ThinkPad, a separately pinned administrator-reviewed exact source
        // and target is required instead; the vendor utility retains its checks.
        return FirmwareInstallPolicy.BlockReason(recorded,selected,fresh,readiness,
            allowReviewedThinkPad:command.Family=="ThinkPad");
    }

    public static (string Status,int ExitCode) Interpret(SilentCommand command,int vendorExit)
    {
        if(command.Family=="ThinkPad"&&vendorExit==1)return ("VendorStaged",3010);
        if(command.IsScript&&vendorExit==0)return ("VendorExitReview",3);
        return ("VendorExitReview",3);
    }
}
