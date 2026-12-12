namespace LenovoBiosManager.Core;

// Pure presentation gate. Actual apply still performs its independent
// policy validation and the service's pre-write rechecks.
public static class ApplyAvailability
{
    public static string? Reason(Inventory? inventory,Setting? setting,string? desired,
        string[] choices,bool choicesFromApi,bool elevated,bool busy,bool attempted)
    {
        if(busy)return "Wait for the current operation to finish.";
        if(attempted)return "A BIOS write was already attempted in this session. Verify firmware before another write.";
        if(inventory is null)return "Click Scan to read the local BIOS.";
        if(!inventory.IsLenovo)return "Not a Lenovo computer.";
        if(setting is null)return "Select a BIOS setting.";
        if(!Policy.IsPilotSetting(setting.Name))return "Read-only in this preview: setting outside the permitted write list.";
        if(!elevated)return "Run Lenovo BIOS Manager as administrator.";
        if(inventory.Warnings.Length!=0)return "Inventory contains warnings. Review Diagnostics; writes are blocked.";
        if(DesktopSettingPolicy.IsCandidate(inventory))
            return DesktopSettingPolicy.Reason(inventory,setting,desired);
        if(!inventory.HasClass("Lenovo_GetBiosSelections")||!inventory.HasClass("Lenovo_SetBiosSetting")||
            !inventory.HasClass("Lenovo_SaveBiosSettings"))return "Required WMI Set, Save and GetBiosSelections interfaces are unavailable.";
        if(inventory.PasswordState!=0)
        {
            var capability=AuthenticatedSettings.Inspect(inventory);
            if(!capability.Eligible)return capability.Detail;
        }
        if(!choicesFromApi)return "Open the value list (Read choices). Only values explicitly returned by firmware can be applied.";
        if(choices.Length==0)return "Firmware returned no selectable values. Rescan and inspect Diagnostics.";
        if(desired is null)return "Select a new value reported by firmware.";
        var change=new Change(setting.Name,setting.Value,desired);
        return inventory.PasswordState==0?Policy.Validate(inventory,change,choices):
            AuthenticatedSettings.Validate(inventory,change,choices);
    }
}
