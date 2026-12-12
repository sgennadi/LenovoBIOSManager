using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class FleetProfileObservationClient
{
    public static FleetProfileObservation Read(string manifestPath,string hash)
    {
        FleetProfileManifest manifest;
        using(var input=File.OpenRead(manifestPath))manifest=FleetProfileDeployment.LoadApproved(input,hash);
        var identity=RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"));
        var inventory=new WmiProvider().Scan();
        if(RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"))!=identity)
            throw new InvalidDataException("Local identity changed during observation.");
        return FleetProfileObservations.Observe(manifest,hash,identity.Target,identity.DeviceHash,inventory,DateTimeOffset.UtcNow);
    }
}
