namespace LenovoBiosManager.Core;

public sealed record PasswordRotationStatus(string Mode,bool Eligible,string Family,string Detail);
public sealed record PasswordRotationResult(string Status,string Message,int CompletedSteps)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AuthenticationRejected{get;init;}
}

public static class PasswordRotation
{
    public static PasswordRotationStatus Inspect(Inventory inventory)
    {
        string family=BiosCapabilities.FamilyHint(inventory);
        PasswordRotationStatus Block(string reason)=>new("Unavailable",false,family,reason);
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||inventory.Settings.Length==0||
            string.IsNullOrWhiteSpace(inventory.BiosVersion)||inventory.BiosVersion=="Unknown")
            return Block("Complete Lenovo inventory required.");
        string identity=$"{inventory.ProductName} {inventory.SystemFamily}";
        string[] families=["ThinkPad","ThinkCentre","ThinkStation"];
        if(families.Count(f=>identity.Contains(f,StringComparison.OrdinalIgnoreCase))!=1)
            return Block("Machine family unknown or ambiguous.");
        if(inventory.PasswordState is not uint mask||(mask&2u)==0||(mask&~67u)!=0)
            return Block("Existing supervisor password required; disk/certificate/unknown protection excluded.");
        if(inventory.HasClass("Lenovo_WmiOpcodeInterface"))
            return new("Opcode",true,family,"Existing SVP rotation only. No legacy fallback after any invocation.");
        if(inventory.HasClass("Lenovo_SetBiosPassword"))
            return new("Legacy",true,family,"Existing SVP rotation only, ASCII/US keyboard.");
        return Block("Supported password API not detected.");
    }

    public static string? Validate(PasswordRotationStatus status,string oldPassword,string newPassword)
    {
        if(!status.Eligible||status.Mode is not ("Opcode" or "Legacy"))return "Password rotation unavailable.";
        // Deliberately limited character subset. Do not send separators or
        // control characters into a firmware command interpreter.
        bool Safe(string s)=>s.Length is >=1 and <=64&&s.All(c=>char.IsAsciiLetterOrDigit(c)||
            (status.Mode=="Opcode"&&"!@#$%^&*()-_=+.".Contains(c)));
        if(!Safe(oldPassword)||!Safe(newPassword))
            return "Unsupported password format for this pilot (ASCII, no delimiters, max 64 characters).";
        if(newPassword.Length<(status.Mode=="Opcode"?8:6))return "New password is too short for the preview policy.";
        if(oldPassword==newPassword)return "New and current passwords must differ.";
        return null;
    }

    // No exception details, raw firmware results or secret parameters escape
    // this boundary. Invoke is synchronous and only used with a verified method.
    public static PasswordRotationResult Execute(PasswordRotationStatus status,string oldPassword,string newPassword,
        Func<string,string> invoke)
    {
        string? reason=Validate(status,oldPassword,newPassword);
        if(reason is not null)return new("Blocked",reason,0);
        int completed=0;
        bool rejected=false;
        try
        {
            bool Step(string command)
            {
                string result=invoke(command);
                if(!string.Equals(result,"Success",StringComparison.OrdinalIgnoreCase))
                {
                    rejected=FirmwareAuthentication.IsAccessDenied(result);
                    return false;
                }
                completed++;
                return true;
            }
            PasswordRotationResult Stopped()=>new PasswordRotationResult("UnknownWriteState",
                "Firmware did not acknowledge the operation. Stop; do not retry or fall back automatically. Inspect BIOS and reboot as appropriate.",completed)
                {AuthenticationRejected=rejected};
            if(status.Mode=="Legacy")
            {
                if(!Step($"pap,{oldPassword},{newPassword},ascii,us;"))return Stopped();
            }
            else
            {
                if(status.Family is "ThinkCentre" or "ThinkStation")
                {if(!Step($"WmiOpcodePasswordAdmin:{oldPassword};"))return Stopped();}
                else if(status.Family!="ThinkPad")return new("Blocked","Unknown machine family.",0);
                if(!Step("WmiOpcodePasswordType:pap;")||
                    !Step($"WmiOpcodePasswordCurrent01:{oldPassword};")||
                    !Step($"WmiOpcodePasswordNew01:{newPassword};")||
                    !Step("WmiOpcodePasswordSetUpdate"))return Stopped();
            }
            return new("Acknowledged","Firmware acknowledged password update. The new password is not independently verified. Retain both passwords securely until confirmed on the test device.",completed);
        }
        catch(Exception)
        {
            return new("UnknownWriteState","Password WMI invocation failed. Details suppressed to avoid exposing credentials. No automatic retry.",completed);
        }
    }
}
