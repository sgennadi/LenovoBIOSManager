namespace LenovoBiosManager.Core;

// Presentation-only guidance. Never infer supported choices, translate firmware
// tokens, or grant permission to write a setting from this catalog.
public static class BiosSettingHelp
{
    private sealed record Entry(string Description,string Kind);
    private static readonly Dictionary<string,Entry> Entries=new(StringComparer.OrdinalIgnoreCase)
    {
        ["WakeOnLAN"]=new("Allows the computer to wake in response to a network wake event. Supported power states depend on the model.","Wake"),
        ["WakeOnLANFromDock"]=new("Controls network wake through a supported dock.","Wake"),
        ["WakeOnLANDock"]=new("Controls network wake through a supported dock.","Wake"),
        ["AfterPowerLoss"]=new("Controls what the computer does when AC power returns after an outage.","Power"),
        ["After Power Loss"]=new("Controls what the computer does when AC power returns after an outage.","Power"),
        ["RestoreACPowerLoss"]=new("Controls what the computer does when AC power returns after an outage.","Power"),
        ["ACPowerRecovery"]=new("Controls what the computer does when AC power returns after an outage.","Power"),
        ["SecureBoot"]=new("Controls UEFI verification of boot components. Changes can affect bootability and BitLocker recovery.","Toggle"),
        ["BootOrder"]=new("Defines the priority of firmware boot targets. Changing this can prevent the installed operating system from booting.","Boot"),
        ["BootMode"]=new("Selects the firmware boot mode, subject to the model and installed operating system.","Boot"),
        ["USBPortAccess"]=new("Controls access to USB ports, subject to model-specific restrictions.","Toggle"),
        ["USB Boot"]=new("Controls whether booting from USB devices is permitted.","Toggle"),
        ["USBBoot"]=new("Controls whether booting from USB devices is permitted.","Toggle"),
        ["WirelessLAN"]=new("Controls availability of the onboard wireless LAN adapter.","Toggle"),
        ["WiFi"]=new("Controls availability of wireless networking.","Toggle"),
        ["Bluetooth"]=new("Controls availability of the onboard Bluetooth adapter.","Toggle"),
        ["VirtualizationTechnology"]=new("Controls hardware-assisted processor virtualization. Required by some hypervisors and security features.","Toggle"),
        ["IntelVirtualizationTechnology"]=new("Controls Intel hardware-assisted processor virtualization.","Toggle"),
        ["IntelVTdFeature"]=new("Controls Intel VT-d I/O virtualization, used for device isolation and assignment.","Toggle"),
        ["VTd"]=new("Controls Intel VT-d I/O virtualization.","Toggle"),
        ["TXTFeature"]=new("Controls Intel Trusted Execution Technology where supported. Other platform security features may be required.","Toggle"),
        ["SecurityChip"]=new("Controls the platform security chip (TPM) on supported models. Changes can affect encryption and recovery.","Toggle"),
        ["TPM"]=new("Controls the trusted platform module on supported models. Changes can affect encryption and recovery.","Toggle"),
        ["Pre-AllocatedMemorySize"]=new("Controls memory reserved for integrated graphics at startup on supported systems. Verify the units and permitted sizes for this model.","Memory"),
        ["FastBoot"]=new("Controls firmware startup optimizations. Some initialization steps may be shortened.","Toggle"),
        ["NumLock"]=new("Controls the initial numeric keypad lock state at startup.","Toggle"),
        ["BootUpNumLockStatus"]=new("Controls the initial numeric keypad lock state at startup.","NumLock"),
        ["OptionKeysDisplay"]=new("Shows or hides firmware startup key prompts. Hiding the prompts does not disable the keys.","OptionKeys"),
        ["HyperThreading"]=new("Controls simultaneous multithreading on supported Intel processors.","Toggle"),
        ["CPUHyperThreading"]=new("Controls simultaneous multithreading on supported Intel processors.","Toggle")
    };

    public const string UnknownSetting="No model-specific description is available. Consult Lenovo documentation for this computer.";
    public const string UnknownValue="No confirmed interpretation for this value. Consult the model-specific Lenovo documentation.";
    public static string Describe(string name)=>Entries.TryGetValue(name,out var entry)?entry.Description:UnknownSetting;
    public static string DescribeValue(string name,string value)
    {
        if(!Entries.TryGetValue(name,out var entry))return UnknownValue;
        string token=value.Trim().ToUpperInvariant();
        if(entry.Kind=="Power")
            return token switch
            {
                "POWER ON" or "POWERON" or "ALWAYS ON" or "ALWAYSON"=> "Turn the computer on when AC power returns.",
                "POWER OFF" or "POWEROFF" or "STAY OFF" or "STAYOFF" or "ALWAYS OFF" or "ALWAYSOFF"=> "Keep the computer off when AC power returns.",
                "LAST STATE" or "LASTSTATE" or "PREVIOUS STATE" or "PREVIOUSSTATE"=> "Restore the power state from before the outage.",
                _=>UnknownValue
            };
        if(entry.Kind=="NumLock")return token switch
        {
            "ON"=>"Start with the keypad in numeric mode.",
            "OFF"=>"Start with the keypad in navigation mode.",
            _=>UnknownValue
        };
        if(entry.Kind=="OptionKeys")return token switch
        {
            "ENABLED"=>"Display the startup option-key prompts.",
            "DISABLED"=>"Hide the startup option-key prompts; the keys remain functional.",
            _=>UnknownValue
        };
        if(entry.Kind is "Toggle" or "Wake")
            return token switch
            {
                "ENABLE" or "ENABLED" or "ON"=> "Enable this feature, subject to the model and other firmware settings.",
                "DISABLE" or "DISABLED" or "OFF"=> "Disable this feature.",
                _=>UnknownValue
            };
        if(entry.Kind=="Boot"&&name.Equals("BootMode",StringComparison.OrdinalIgnoreCase))
            return token switch
            {
                "UEFI" or "UEFI ONLY" or "UEFIONLY"=> "Use UEFI boot mode.",
                "LEGACY" or "LEGACY ONLY" or "LEGACYONLY"=> "Use legacy BIOS-compatible boot mode where supported.",
                _=>UnknownValue
            };
        return UnknownValue;
    }

    public static string ValueSummary(string name,string value)=>value+": "+DescribeValue(name,value);
}
