using System.Net;
using System.Net.Sockets;

namespace LenovoBiosManager.Core;

public sealed record ManualTargetResolution(string Status,string Message,string Requested,string? Target=null);

// Pure parsing and injected DNS lookup: never expands lists/subnets, changes
// the authenticated WMI transport, or chooses a device from arbitrary AD hits.
public static class ManualRemoteTarget
{
    private static bool TryAddress(string input,out IPAddress? address)
    {
        if(!IPAddress.TryParse(input,out address))return false;
        if(address.AddressFamily==AddressFamily.InterNetwork)
        {
            byte[] bytes=address.GetAddressBytes();
            return input==address.ToString()&&bytes[0] is >0 and <224&&bytes[0]!=127&&
                !(bytes[0]==169&&bytes[1]==254);
        }
        return address.AddressFamily==AddressFamily.InterNetworkV6&&input.Contains(':')&&!input.Contains('%')&&
            address.ScopeId==0&&!address.IsIPv4MappedToIPv6&&!IPAddress.IsLoopback(address)&&
            !address.Equals(IPAddress.IPv6Any)&&!address.IsIPv6Multicast&&!address.IsIPv6LinkLocal;
    }
    private static bool ShortName(string input)=>DirectoryInventoryPolicy.ValidLabel(input)&&
        input.Any(char.IsAsciiLetter)&&!input.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&
        !IPAddress.TryParse(input,out _);
    public static bool ValidInput(string? value)
    {
        string input=value?.Trim()??"";
        return input.Length<=253&&(TryAddress(input,out _)||DirectoryInventoryPolicy.ValidFqdn(input)||ShortName(input));
    }
    private static bool ExactDomain(string host,string domain)=>
        DirectoryInventoryPolicy.ValidFqdn(domain)&&host[(host.IndexOf('.')+1)..].Equals(domain,StringComparison.OrdinalIgnoreCase);
    public static ManualTargetResolution Resolve(string? value,string? domainHint,string? credentialDomain,
        Func<IPAddress,string?> reverse,Func<string,IPAddress[]> forward)
    {
        string input=value?.Trim()??"";
        ManualTargetResolution Stop(string status,string message)=>new(status,message,input);
        if(!ValidInput(input))return Stop("Blocked","Enter a single computer name, FQDN or unicast IPv4/IPv6 address. No ranges, loopback, unspecified or link-local addresses.");
        string host=input;
        bool byIp=TryAddress(input,out var address);
        try
        {
            if(byIp)
            {
                host=reverse(address!)??"";
                if(host.EndsWith('.'))host=host[..^1];
                if(!DirectoryInventoryPolicy.ValidFqdn(host))
                    return Stop("Unavailable","IP address has no usable reverse DNS computer FQDN. Enter the actual computer name instead.");
            }
            else if(ShortName(input))
            {
                string suffix=(credentialDomain??domainHint??"").Trim();
                if(!DirectoryInventoryPolicy.ValidFqdn(suffix))
                    return Stop("Blocked","No AD DNS domain is known for this short name. Enter an FQDN or configure Domain Session.");
                host=input+"."+suffix;
            }
            if(!DirectoryInventoryPolicy.ValidFqdn(host))
                return Stop("Blocked","Resolved computer name is not a valid domain FQDN.");
            if(credentialDomain is not null&&!ExactDomain(host,credentialDomain))
                return Stop("Blocked","Computer is outside the selected domain session. No credential sent.");
            host=host.ToLowerInvariant();
            if(byIp&&!forward(host).Any(ip=>ip.Equals(address)))
                return Stop("IdentityMismatch","Reverse DNS name does not resolve back to the requested IP. No WMI query attempted.");
            return new("Ready",byIp?"Reverse and forward DNS agree; authenticate the resolved FQDN using Kerberos.":
                "Explicit domain computer name selected.",input,host);
        }
        catch(Exception ex)
        {
            // Resolver diagnostics need neither raw exception text nor credentials.
            return Stop("Unavailable","DNS resolution failed ("+ex.GetType().Name+"). Check DNS or enter the actual computer FQDN.");
        }
    }
}
