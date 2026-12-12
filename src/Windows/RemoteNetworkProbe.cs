using System.Net;
using System.Net.Sockets;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

internal static class RemoteNetworkProbe
{
    private const int MaxAddresses=8;
    private static bool Usable(IPAddress ip)
    {
        if(IPAddress.IsLoopback(ip)||ip.IsIPv4MappedToIPv6)return false;
        if(ip.AddressFamily==AddressFamily.InterNetwork)
        {
            byte[] b=ip.GetAddressBytes();
            return b[0] is >0 and <224&&b[0]!=127&&!(b[0]==169&&b[1]==254);
        }
        return ip.AddressFamily==AddressFamily.InterNetworkV6&&ip.ScopeId==0&&
            !ip.Equals(IPAddress.IPv6Any)&&!ip.IsIPv6Multicast&&!ip.IsIPv6LinkLocal;
    }
    internal static async Task<RemoteNetworkObservation> CheckAsync(string target,CancellationToken token)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target))
            return new(RemoteDnsState.NotTested,RemoteRpcState.NotTested,"Invalid target; no network probe.");
        IPAddress[] addresses;
        using(var dns=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            dns.CancelAfter(TimeSpan.FromSeconds(3));
            try{addresses=await Dns.GetHostAddressesAsync(target,dns.Token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(OperationCanceledException){return new(RemoteDnsState.Timeout,RemoteRpcState.NotTested,"DNS lookup exceeded 3 seconds.");}
            catch(SocketException ex){return new(RemoteDnsState.Unavailable,RemoteRpcState.NotTested,"DNS lookup failed ("+ex.SocketErrorCode+").");}
            catch(Exception ex){return new(RemoteDnsState.Unknown,RemoteRpcState.NotTested,"DNS lookup incomplete ("+ex.GetType().Name+").");}
        }
        token.ThrowIfCancellationRequested();
        addresses=addresses.Where(Usable).Distinct().Take(MaxAddresses+1).ToArray();
        if(addresses.Length==0)return new(RemoteDnsState.Unavailable,RemoteRpcState.NotTested,"No usable unicast DNS address.");
        if(addresses.Length>MaxAddresses)return new(RemoteDnsState.Resolved,RemoteRpcState.Unknown,"Too many DNS addresses for a bounded automatic probe.");
        // Try all eligible addresses within one shared deadline. No credentials,
        // RPC payload, arbitrary ports or address ranges are sent or probed.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        async Task<RemoteRpcState> Connect(IPAddress address)
        {
            try
            {
                using var socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                await socket.ConnectAsync(new IPEndPoint(address,135),timeout.Token).ConfigureAwait(false);
                return RemoteRpcState.Reachable;
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(OperationCanceledException){return RemoteRpcState.NoResponse;}
            catch(SocketException ex){return ex.SocketErrorCode switch
            {
                SocketError.ConnectionRefused=>RemoteRpcState.Refused,
                SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown=>RemoteRpcState.NoResponse,
                _=>RemoteRpcState.Unknown
            };}
            catch(Exception){return RemoteRpcState.Unknown;}
        }
        var results=await Task.WhenAll(addresses.Select(Connect)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var state=results.Contains(RemoteRpcState.Reachable)?RemoteRpcState.Reachable:
            results.All(x=>x==RemoteRpcState.Refused)?RemoteRpcState.Refused:
            results.Contains(RemoteRpcState.Unknown)?RemoteRpcState.Unknown:RemoteRpcState.NoResponse;
        return new(RemoteDnsState.Resolved,state,$"{addresses.Length} DNS address(es); bounded TCP 135 probe (2-second budget).");
    }
}
