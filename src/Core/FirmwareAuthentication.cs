namespace LenovoBiosManager.Core;

// Only standardized vendor statuses cross the secret-bearing WMI boundary.
public static class FirmwareAuthentication
{
    public static bool IsAccessDenied(string? result)=>string.Equals(result,"Access Denied",StringComparison.OrdinalIgnoreCase);
    public static string Normalize(object? value)=>value is string text?
        Policy.Success(text)?"Success":IsAccessDenied(text)?"Access Denied":"Not acknowledged":
        "Not acknowledged";
}
