namespace LenovoBiosManager.Core;

// Advisory offline help only. This catalog is not a source of supported
// options, defaults, permissions or aliases for the firmware write policy.
public sealed record BiosHelpEntry(string Category,string Description,string Source,IReadOnlyDictionary<string,string> Meanings);

public static class BiosSettingHelp
{
    public const string Reference="https://docs.lenovocdrt.com/ref/bios/settings/";
    private const string Desktop=Reference+"thinkcentre/";
    private static readonly IReadOnlyDictionary<string,BiosHelpEntry> Catalog=Build();

    private static IReadOnlyDictionary<string,BiosHelpEntry> Build()
    {
        var entries=new Dictionary<string,BiosHelpEntry>(StringComparer.OrdinalIgnoreCase);
        void Add(string[] names,string category,string description,string page,params (string Value,string Meaning)[] meanings)
        {
            var values=meanings.ToDictionary(x=>x.Value,x=>x.Meaning,StringComparer.OrdinalIgnoreCase);
            var entry=new BiosHelpEntry(category,description,page.Length==0?Reference:Desktop+page+"/",values);
            foreach(string name in names)entries.Add(name,entry);
        }
        void Toggle(string[] names,string category,string description,string page,string enabled,string disabled)=>
            Add(names,category,description,page,("Enabled",enabled),("Enable",enabled),("Disabled",disabled),("Disable",disabled));

        Add(["WakeOnLAN","WakeOnLANFromDock","WakeOnLANDock"],"Power / network",
            "Controls network-triggered wake-up. Supported sleep states and adapter behavior depend on the model.","automatic_power_on",
            ("Enabled","Allow supported network wake events."),("Enable","Allow supported network wake events."),
            ("Disabled","Do not wake through this setting."),("Disable","Do not wake through this setting."),
            ("Primary","Use the firmware's primary wake policy; check the model's startup-sequence behavior."),
            ("Automatic","Use the firmware's automatic wake policy; the exact boot path is model-dependent."));
        Add(["AfterPowerLoss","After Power Loss","RestoreACPowerLoss","ACPowerRecovery"],"Power",
            "Controls what happens when AC power returns after a power interruption.","power",
            ("Power On","Start when AC returns."),("On","Start when AC returns."),("Power Off","Stay powered off."),
            ("Off","Stay powered off."),("Last State","Restore the prior power state."));
        Toggle(["SmartPowerOn"],"Power","Keyboard-triggered power-on through a designated USB port.","power",
            "Allow the supported Alt+P power-on shortcut.","Turn off the shortcut.");
        Toggle(["EnhancedPowerSavingMode"],"Power","Reduces off-state power use; can restrict network and other wake sources.","power",
            "Use the lower-power off state; scheduled wake may be the only supported wake source.","Use normal off-state behavior.");
        Add(["WakeUpOnAlarm"],"Power","Schedules automatic power-on.","automatic_power_on",
            ("Disabled","No firmware alarm wake."),("User Defined","Use configured alarm events."),
            ("Single Event","One scheduled event."),("Daily Event","Repeat daily."),("Weekly Event","Repeat weekly."));
        Add(["StartupSequence"],"Startup","Selects a firmware startup sequence for an automatic wake event; check model-specific boot order.","automatic_power_on",
            ("Primary","Use the primary startup sequence."),("Automatic","Use the model's automatic sequence policy."),
            ("Boot Order","Use the configured boot order."),("Network Group","Select the network boot group."),("Storage Group","Select the storage boot group."));
        Add(["BootOrder","PrimaryBootSequence","AutomaticBootSequence","ErrorBootSequence"],"Startup",
            "Determines the sequence of devices considered for booting. Changes may prevent the installed OS from starting.","",
            ("Boot Order","Use the configured boot order."));
        Toggle(["USBPortAccess"],"Devices / USB","Controls overall USB port access.","usb_setup","Allow USB access.","Block USB access.");
        Toggle(["USBBiosSupport"],"Devices / USB","Controls pre-OS USB keyboard and mouse support.","usb_setup",
            "Allow BIOS USB input support.","Disable BIOS USB input support.");
        Toggle(["USBEnumerationDelay"],"Devices / USB","Adds detection time for USB devices during startup.","usb_setup",
            "Allow extra detection time; POST can take longer.","Use normal detection timing.");
        Toggle(["FrontUSBPorts"],"Devices / USB","Controls front USB connectors.","usb_setup","Allow front ports.","Disable front ports.");
        Toggle(["RearUSBPorts"],"Devices / USB","Controls rear USB connectors.","usb_setup","Allow rear ports.","Disable rear ports.");
        for(int i=1;i<=10;i++)
            Toggle(["USBPort"+i],"Devices / USB","Controls the numbered USB connector; physical mapping varies by model.","usb_setup","Allow this port.","Disable this port.");
        Add(["SmartUSBProtection"],"Security / USB","Restricts USB storage access in Windows.","security",
            ("Disabled","Allow reading and writing USB storage, subject to OS policy."),
            ("Read Only","Read USB storage, but block writing to it."),("No Access","Block USB storage use in Windows."));
        Toggle(["EISTSupport"],"CPU","Intel SpeedStep frequency/voltage scaling.","cpu_setup","Allow dynamic power scaling.","Disable this scaling feature.");
        Toggle(["SpeedShiftTechnology"],"CPU","Hardware-managed Intel frequency selection.","cpu_setup","Allow hardware frequency control.","Disable Speed Shift.");
        Toggle(["HyperThreadingTechnology"],"CPU","Controls logical threads per supported CPU core.","cpu_setup","Expose supported logical threads.","Disable Hyper-Threading.");
        Toggle(["CoreMultiProcessing"],"CPU","Controls available processor cores.","cpu_setup","Expose multiple cores.","Restrict core availability.");
        Toggle(["VirtualizationTechnology","IntelVirtualizationTechnology"],"CPU / virtualization","CPU virtualization support.","cpu_setup",
            "Expose hardware virtualization to supported software.","Disable CPU virtualization support.");
        Toggle(["VTdFeature"],"CPU / virtualization","Intel I/O virtualization and DMA isolation.","cpu_setup","Enable VT-d.","Disable VT-d.");
        Toggle(["IOMMU"],"CPU / virtualization","Controls I/O memory translation and isolation.","cpu_setup","Enable IOMMU.","Disable IOMMU.");
        Toggle(["TXTFeature"],"CPU / security","Intel Trusted Execution Technology; supports measured launch with compatible platform components.","cpu_setup",
            "Enable TXT capability where supported.","Disable TXT capability.");
        Toggle(["C1ESupport"],"CPU / power","Controls the enhanced CPU idle state.","cpu_setup","Allow C1E idle savings.","Disable C1E.");
        Add(["CStateSupport"],"CPU / power","Controls available CPU idle states.","cpu_setup",
            ("C1","Permit C1."),("C1C3","Permit C1 and C3."),("C1C3C6","Also permit C6."),
            ("C1C3C6C7","Also permit C7."),("C1C3C6C7C8","Also permit C8."),("C1C3C6C7C8C10","Also permit C10."));
        Toggle(["TurboMode"],"CPU / performance","Controls boost frequencies above base speed within thermal and power limits.","cpu_setup",
            "Permit processor boost.","Disable processor boost.");
        Add(["SelectActiveVideo"],"Devices / graphics","Selects the primary graphics output.","video_setup",
            ("Auto","Let firmware select the graphics device."),("IGD","Choose integrated graphics."),("PEG","Choose PCIe graphics."));
        Add(["Pre-AllocatedMemorySize"],"Devices / graphics","Reserves system memory for integrated graphics.","video_setup",
            ("32MB","Reserve 32 MB."),("64MB","Reserve 64 MB."),("96MB","Reserve 96 MB."),("128MB","Reserve 128 MB."),("160MB","Reserve 160 MB."));
        Add(["TotalGraphicsMemory"],"Devices / graphics","Controls the shared graphics memory allocation.","video_setup",
            ("Maximum","Allow the highest supported allocation."),("128MB","Select 128 MB."),("256MB","Select 256 MB."));
        Add(["UMAFrameBufferSize"],"Devices / graphics","Controls integrated graphics frame-buffer memory.","video_setup",
            ("Auto","Allow firmware to choose."),("512MB","Select 512 MB."),("1024MB","Select 1024 MB."),("2048MB","Select 2048 MB."));
        Toggle(["SecureBoot"],"Security / startup","UEFI validation of trusted boot components; changes can affect boot and BitLocker recovery.","secure_boot",
            "Enforce Secure Boot policy.","Stop enforcing Secure Boot policy.");
        Toggle(["WindowsUEFIFirmwareUpdate"],"Security / updates","Controls firmware updates delivered through Windows UEFI mechanisms.","security",
            "Allow this update mechanism.","Do not process Windows UEFI firmware updates.");
        Add(["SecureRollBackPrevention"],"Security / updates","Controls restrictions on reflashing older or current firmware.","security",
            ("Yes","Enforce rollback prevention."),("No","Do not enforce this restriction; other vendor checks may still block a flash."));
        Toggle(["CoverTamperDetected"],"Security","Chassis-opening detection.","security","Enable intrusion detection.","Disable this detection.");
        Toggle(["ConfigurationChangeDetection"],"Security","Detects hardware configuration changes at startup.","security","Report supported changes during POST.","Disable these notifications.");
        Toggle(["DeviceGuard"],"Security","A firmware security policy that may change virtualization, security and boot-device behavior.","security",
            "Enable the model-specific security policy; inspect its dependencies.","Disable that policy; individual settings may remain enabled.");
        // General references: exact labels and interactions vary across Think families.
        Toggle(["SecurityChip","TPM"],"Security","Controls the platform security chip used by features such as measured boot and BitLocker.","",
            "Make the supported security chip available.","Disable availability; recovery may be required.");
        Toggle(["WirelessLAN","WiFi","WirelessLANAccess"],"Devices / network","Controls built-in wireless network access where implemented.","",
            "Allow wireless network hardware.","Disable wireless network hardware.");
        Toggle(["Bluetooth","BluetoothAccess"],"Devices / network","Controls built-in Bluetooth access where implemented.","",
            "Allow Bluetooth hardware.","Disable Bluetooth hardware.");
        Toggle(["PXEBoot","NetworkBoot"],"Startup / network","Controls pre-OS network boot capability.","",
            "Allow supported network boot.","Disable this network boot capability.");
        Add(["BootMode","UEFILegacyBoot"],"Startup","Controls supported firmware boot modes. Match the installed OS and disk configuration.","",
            ("UEFI","Use UEFI boot."),("Legacy","Use legacy boot where supported."),("Both","Permit both modes where supported."));
        Add(["SATAControllerMode","SATAMode"],"Devices / storage","Controls the storage controller operating mode. Changing it can make Windows unbootable.","",
            ("AHCI","Use AHCI controller mode."),("RAID","Use the supported RAID controller mode."));
        Toggle(["IntelVMD","VMDController"],"Devices / storage","Controls Intel Volume Management Device presentation of storage; boot drivers may be affected.","",
            "Enable supported VMD presentation.","Disable VMD presentation.");
        return entries;
    }

    public static BiosHelpEntry? Find(string name)=>Catalog.TryGetValue(name,out var entry)?entry:null;
    public static string Meaning(string name,string value)
    {
        var entry=Find(name);
        if(entry?.Meanings.TryGetValue(value,out var meaning)==true)return meaning;
        // These are label explanations, not model-specific claims. Never
        // infer numeric ranges, passwords, dependencies or undocumented modes.
        string? label=value.ToUpperInvariant() switch
        {
            "ENABLE" or "ENABLED"=>"The named feature is enabled.",
            "DISABLE" or "DISABLED"=>"The named feature is disabled.",
            "AUTO" or "AUTOMATIC"=>"A firmware-managed automatic mode.",
            "YES"=>"Affirmative selection.",
            "NO"=>"Negative selection.",
            _=>null
        };
        return label is null?"Exact effect not documented in the built-in help; consult the model reference.":
            label+" Exact model-specific behavior is not verified in the built-in help.";
    }
}
