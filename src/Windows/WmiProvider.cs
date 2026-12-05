using System.Management;
using System.Security.Principal;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed class WmiProvider : IBiosProvider
{
    private const string BiosNamespace = @"root\wmi";
    private const string CimNamespace = @"root\cimv2";
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    public static string BackupDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LenovoBIOSManager", "Backups");
    private static object? Property(ManagementBaseObject obj, string name) =>
        obj.Properties.Cast<PropertyData>().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
    private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
    private static ManagementObjectSearcher Search(string ns, string query) => new(new ManagementScope(ns), new ObjectQuery(query), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(25), ReturnImmediately = true });
    private static T[] Query<T>(string ns, string query, Func<ManagementObject,T> map)
    {
        using var searcher = Search(ns, query);
        using var results = searcher.Get();
        var items = new List<T>();
        foreach (ManagementObject obj in results) { using (obj) items.Add(map(obj)); }
        return items.ToArray();
    }
    private static T ReadOr<T>(Func<T> read, T fallback, List<string> warnings, string label)
    {
        try { return read(); }
        catch (Exception ex) { warnings.Add($"{label}: {ex.GetType().Name}: {ex.Message}"); return fallback; }
    }
    public Inventory Scan()
    {
        var warnings = new List<string>();
        var machine = ReadOr(() => Query(CimNamespace, "SELECT Manufacturer, Model FROM Win32_ComputerSystem", x => (Text(Property(x,"Manufacturer")), Text(Property(x,"Model")))).Single(), ("Unknown", "Unknown"), warnings, "Computer identity");
        var bios = ReadOr(() => Query(CimNamespace,"SELECT SMBIOSBIOSVersion FROM Win32_BIOS", x => Text(Property(x,"SMBIOSBIOSVersion"))).Single(), "Unknown", warnings, "BIOS version");
        if (!machine.Item1.Contains("LENOVO", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Lenovo hardware not identified; vendor WMI will not be accessed.");
            return new(machine.Item1,machine.Item2,bios,null,[],[],warnings.ToArray(),DateTimeOffset.Now);
        }
        var classes = ReadOr(() =>
        {
            using var searcher = Search(BiosNamespace, "SELECT * FROM meta_class WHERE __CLASS LIKE 'Lenovo_%'");
            using var results = searcher.Get();
            var found = new List<string>();
            foreach (ManagementBaseObject obj in results) { using (obj) { var name = Text(obj.ClassPath.ClassName); if (name.StartsWith("Lenovo_",StringComparison.OrdinalIgnoreCase)) found.Add(name); } }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToArray();
        }, Array.Empty<string>(), warnings, "WMI class discovery");
        var settings = ReadOr(() => Query(BiosNamespace, "SELECT CurrentSetting FROM Lenovo_BiosSetting", x => Codec.ParseSetting(Text(Property(x,"CurrentSetting"))))
            .OfType<Setting>().OrderBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ToArray(), Array.Empty<Setting>(), warnings, "BIOS settings");
        uint? password = ReadOr<uint?>(() =>
        {
            var states = Query(BiosNamespace,"SELECT PasswordState FROM Lenovo_BiosPasswordSettings", x => Property(x,"PasswordState"));
            return states.Length == 1 && states[0] is not null ? Convert.ToUInt32(states[0],System.Globalization.CultureInfo.InvariantCulture) : null;
        },null,warnings,"Password state");
        return new(machine.Item1,machine.Item2,bios,password,classes,settings,warnings.ToArray(),DateTimeOffset.Now);
    }
    private static (string Status, object? Selections) Invoke(string className, string method, string? argument, string argumentName)
    {
        using var searcher = Search(BiosNamespace, $"SELECT * FROM {className}");
        using var results = searcher.Get();
        // A singleton is required; never select an arbitrary instance.
        if (results.Count != 1) throw new InvalidOperationException($"{className}: expected exactly one WMI instance.");
        foreach (ManagementObject instance in results)
        {
            using (instance)
            {
                using var input = instance.GetMethodParameters(method);
                if (input is not null)
                {
                    var parameters = input.Properties.Cast<PropertyData>().ToArray();
                    if (argument is not null)
                    {
                        var parameter = parameters.SingleOrDefault(p=>p.Name.Equals(argumentName,StringComparison.OrdinalIgnoreCase));
                        if (parameter is null || parameters.Length != 1) throw new InvalidOperationException("Unexpected WMI input schema.");
                        input[parameter.Name] = argument;
                    }
                    else if (parameters.Length == 1 && parameters[0].Name.Equals("parameter",StringComparison.OrdinalIgnoreCase)) input[parameters[0].Name] = "";
                    else if (parameters.Length != 0) throw new InvalidOperationException("Unexpected WMI save schema.");
                }
                else if (argument is not null) throw new InvalidOperationException("Missing WMI input schema.");
                using var output = instance.InvokeMethod(method,input,new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(30) });
                if (output is null) return ("No return value",null);
                return (Text(Property(output,"return") ?? Property(output,"ReturnValue")),Property(output,"Selections"));
            }
        }
        throw new InvalidOperationException("WMI instance unavailable.");
    }
    public string[] Selections(string name)
    {
        if (!Policy.IsSafeToken(name)) return [];
        var result = Invoke("Lenovo_GetBiosSelections","GetBiosSelections",name,"Item");
        if (!Policy.Success(result.Status)) return [];
        string[] raw = result.Selections switch { string s => s.Split(','), string[] a => a, _ => [] };
        return raw.Where(Policy.IsSafeToken).Distinct(StringComparer.Ordinal).ToArray();
    }
    public string Stage(string name,string value)
    {
        if (!IsAdministrator()) throw new UnauthorizedAccessException("Administrator rights required.");
        if (!Policy.IsPilotSetting(name) || !Policy.IsSafeToken(name) || !Policy.IsSafeToken(value)) throw new InvalidOperationException("Unsafe input.");
        return Invoke("Lenovo_SetBiosSetting","SetBiosSetting",$"{name},{value}","parameter").Status;
    }
    public string Save()
    {
        if (!IsAdministrator()) throw new UnauthorizedAccessException("Administrator rights required.");
        return Invoke("Lenovo_SaveBiosSettings","SaveBiosSettings",null,"parameter").Status;
    }
}
