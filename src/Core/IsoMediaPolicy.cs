namespace LenovoBiosManager.Core;

public static class IsoMediaPolicy
{
    public static string? OpticalDeviceName(string? physicalPath)
    {
        const string prefix=@"\\.\CDROM";
        if(physicalPath is null||!physicalPath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
        string number=physicalPath[prefix.Length..];
        if(number.Length is <1 or >10||!number.All(char.IsAsciiDigit)||
            !uint.TryParse(number,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _))
            return null;
        return "CDROM"+number;
    }

    public static string? FindUniqueDrive(string expectedDevice,IEnumerable<(string Root,string Device)> drives)
    {
        var matches=drives.Where(d=>d.Root.Length==3&&char.IsAsciiLetter(d.Root[0])&&d.Root[1]==':'&&
            d.Root[2]=='\\'&&string.Equals(d.Device,expectedDevice,StringComparison.OrdinalIgnoreCase))
            .Select(d=>d.Root).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
}
