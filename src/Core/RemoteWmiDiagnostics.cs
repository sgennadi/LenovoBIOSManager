namespace LenovoBiosManager.Core;

// Diagnostic classification is advisory. A HRESULT alone does not establish
// which account, DCOM ACL, namespace ACL or provider policy caused a denial.
public static class RemoteWmiDiagnostics
{
    public static string SingleLine(string? message)=>string.Join(" ",(message??"").Split((char[]?)null,
        StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).TrimEnd(' ','.');
    public static string Describe(string stage,int hresult)
    {
        string hint=unchecked((uint)hresult) switch
        {
            0x80070005 => "Access denied (E_ACCESSDENIED). Check the current domain account, target DCOM remote access/activation and WMI namespace permissions.",
            0x80041003 => "WMI access denied (WBEM_E_ACCESS_DENIED). Check Remote Enable and Enable Account on the indicated namespace and provider-specific permissions.",
            0x80041062 => "WMI privilege not held. Check the required authorized provider permissions.",
            0x800706BA => "RPC server unavailable. Check target availability, DNS, WMI/DCOM services and the domain firewall's scoped WMI/RPC rules.",
            0x800706BE => "RPC call failed. Check target availability, WMI/RPC service health and event logs.",
            0x80090322 => "Kerberos target principal mismatch. Check DNS, the target HOST SPN and duplicate SPNs.",
            0x8009030E => "Kerberos credentials unavailable. Check the current domain logon and ticket availability.",
            0x8007052E => "Windows logon failed. Check the selected account and logon restrictions.",
            0x8009030C => "Security logon denied. Check the domain account and applicable logon policy.",
            0x8004100E => "WMI namespace not found. Verify the indicated namespace on the target.",
            0x80041064 => "Alternate credentials are not supported by local WMI. Use local Scan with the current Windows identity.",
            0x80041010 => "WMI class not found. Verify the class and supported model on the target.",
            _ => "Unclassified failure. Check the indicated stage, HRESULT and target event logs."
        };
        return stage+" | HRESULT 0x"+unchecked((uint)hresult).ToString("X8",System.Globalization.CultureInfo.InvariantCulture)+
            " | "+hint+" No local fallback; no authentication downgrade.";
    }
}
