namespace LenovoBiosManager.Core;

public enum RemoteDnsState { NotTested, Resolved, Unavailable, Timeout, Unknown }
public enum RemoteRpcState { NotTested, Reachable, Refused, NoResponse, Unknown }

// An unauthenticated DNS/TCP observation is only a transport hint. It
// establishes neither the Windows identity nor WMI access or BIOS permission.
public sealed record RemoteNetworkObservation(RemoteDnsState Dns,RemoteRpcState Rpc,string Detail)
{
    public string? BlockingStatus=>Dns is RemoteDnsState.Unavailable or RemoteDnsState.Timeout?"DNS unavailable":
        Dns!=RemoteDnsState.Resolved?"Unknown":
        Rpc switch
        {
            RemoteRpcState.Reachable=>null,
            RemoteRpcState.Refused=>"RPC unavailable",
            RemoteRpcState.NoResponse=>"No response",
            _=>"Unknown"
        };
    public string Summary=>"DNS: "+Dns+" | TCP 135: "+Rpc;
    public string Recommendation=>BlockingStatus is null?
        "TCP 135 accepted a connection; Windows identity and WMI must still be authenticated. Dynamic RPC ports can still be blocked.":
        Dns!=RemoteDnsState.Resolved?
        "Check the computer's DNS registration and the DNS server. An explicit Read BIOS remains available.":
        Rpc==RemoteRpcState.Refused?
        "TCP 135 refused the connection. Check the target RPC endpoint mapper, routing and authorized firewall policy.":
        "TCP 135 could not be confirmed. The computer may be off, unreachable or filtered; do not infer that it is offline. An explicit Read BIOS remains available.";
}
