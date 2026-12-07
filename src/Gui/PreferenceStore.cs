using Microsoft.Win32;
using LenovoBiosManager.Core;
using System.Globalization;
using System.IO;

namespace LenovoBiosManager.Gui;

internal static class PreferenceStore
{
    private const string Key=@"Software\LenovoBIOSManager\Preferences";
    internal static string Theme=>Read("Theme") switch{"Dark"=>"Dark","Light"=>"Light",_=>"System"};
    internal static string? LastError{get;private set;}
    private static string? Read(string name)
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(Key,false);
            return key?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {LastError="Preferences unavailable.";return null;}
    }
    private static bool Write(string name,string? value)
    {
        try
        {
            using var key=Registry.CurrentUser.CreateSubKey(Key,true);
            if(value is null)key.DeleteValue(name,false);
            else key.SetValue(name,value,RegistryValueKind.String);
            LastError=null;return true;
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {LastError="Preferences could not be saved.";return false;}
    }
    internal static bool SaveTheme(string theme)=>Write("Theme",theme is "Dark" or "Light"?theme:"System");
    internal static (double Width,double Height)? MainSize
    {
        get
        {
            var parts=Read("MainSize")?.Split(';');
            if(parts is not {Length:2}||!double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double w)||
                !double.TryParse(parts[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double h)||
                !double.IsFinite(w)||!double.IsFinite(h)||w is <640 or >3840||h is <480 or >2160)return null;
            return (w,h);
        }
    }
    internal static void SaveSize(double w,double h)
    {
        if(double.IsFinite(w)&&double.IsFinite(h)&&w>0&&h>0)
            Write("MainSize",Math.Clamp(w,640,3840).ToString("F0",CultureInfo.InvariantCulture)+";"+
                Math.Clamp(h,480,2160).ToString("F0",CultureInfo.InvariantCulture));
    }
    internal static string ValidateFolder(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>340||value.Any(char.IsControl))return "";
        try{return value.StartsWith(@"\\",StringComparison.Ordinal)?
            FirmwareSharePolicy.ShareRoot(value):FirmwareReportingPlanner.ClientPath(value);}
        catch(ArgumentException){return "";}
        catch(InvalidDataException){return "";}
    }
    internal static string ReportFolder=>ValidateFolder(Read("ReportFolder"));
    internal static bool SaveFolder(string path)
    {
        string value=ValidateFolder(path);
        if(value.Length==0){LastError="Use a literal local directory or ordinary FQDN share root.";return false;}
        return Write("ReportFolder",value);
    }
    internal static bool ForgetFolder()=>Write("ReportFolder",null);
}
