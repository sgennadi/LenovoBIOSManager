namespace LenovoBiosManager.Core;

public static class WinPeInjectionPolicy
{
    public const string ToolName="LenovoBIOSManager.WinPE.exe";
    public const string ImageDirectory="LenovoBIOSManager";
    public static string? BlockReason(WimReport image)
    {
        if(!image.Eligible)return "An explicitly bootable single-part AMD64 WindowsPE image is required.";
        return null;
    }
    // DISM /English /Get-Packages /Format:Table. Require an installed,
    // neutral-language AMD64 optional component; do not infer state from
    // a localized message, a language satellite or a file being present.
    public static bool HasRequiredPackages(string output)
    {
        bool Installed(string name)
        {
            int matches=0;
            foreach(string line in output.Split('\n'))
            {
                var columns=line.Split('|').Select(c=>c.Trim()).ToArray();
                if(columns.Length<2)continue;
                var identity=columns[0].Split('~');
                if(identity.Length!=5||
                    !identity[0].Equals("Microsoft-Windows-WinPE-"+name+"-Package",StringComparison.OrdinalIgnoreCase)||
                    !identity[1].Equals("31bf3856ad364e35",StringComparison.OrdinalIgnoreCase)||
                    !identity[2].Equals("amd64",StringComparison.OrdinalIgnoreCase)||
                    identity[3].Length!=0||!Version.TryParse(identity[4],out _))continue;
                if(!columns[1].Equals("Installed",StringComparison.OrdinalIgnoreCase))return false;
                matches++;
            }
            return matches==1;
        }
        return Installed("WMI")&&Installed("NetFX");
    }
    public static bool SameImageLayout(WimReport source,WimReport result)=>
        source.Eligible&&result.Eligible&&source.BootIndex==result.BootIndex&&
        source.ImageCount==result.ImageCount&&source.Images.OrderBy(i=>i.Index)
            .SequenceEqual(result.Images.OrderBy(i=>i.Index));
}
