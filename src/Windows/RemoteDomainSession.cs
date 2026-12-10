using System.Management;
using System.Net;
using System.Security;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

internal sealed class RemoteDomainCredential:IDisposable
{
    internal RemoteDomainAccount Account{get;}
    private readonly SecureString secret;
    internal RemoteDomainCredential(RemoteDomainAccount account,SecureString password)
    {
        if(password.Length is <1 or >1024)throw new ArgumentException("A nonempty domain password is required.");
        Account=account;secret=password.Copy();secret.MakeReadOnly();
    }
    internal RemoteDomainCredential Copy()=>new(Account,secret);
    internal void RequireTarget(string host)
    {
        if(!Account.Allows(host))throw new UnauthorizedAccessException("Target outside the selected domain session.");
    }
    internal void Apply(ConnectionOptions options,string target)
    {
        RequireTarget(target);
        options.Username=Account.Login;
        options.SecurePassword=secret;
    }
    internal NetworkCredential LdapCredential()=>new(Account.LdapUser,secret,Account.LdapDomain);
    public void Dispose()=>secret.Dispose();
}

// One process-local session, never persisted or used for local BIOS/SYSTEM.
public static class RemoteDomainSession
{
    private static readonly object Gate=new();
    private static RemoteDomainCredential? current;
    private static string? controller;
    public static string? Controller{get{lock(Gate)return controller;}}
    public static RemoteDomainAccount? Account{get{lock(Gate)return current?.Account;}}
    public static string Description=>Account is { } a?"Domain session: "+a.Login+" ("+a.Domain+")":"Current Windows credentials";
    internal static RemoteDomainCredential? Acquire(){lock(Gate)return current?.Copy();}
    public static string Connect(string domain,string user,SecureString password,string controller)
    {
        var account=RemoteDomainAccount.Parse(domain,user);
        using var candidate=new RemoteDomainCredential(account,password);
        // Validate only the explicitly selected domain and DC. No fallback,
        // automatic retries or replacement of the session on a failed bind.
        string dc=ActiveDirectoryInventory.ValidateInventoryCredential(candidate,controller);
        lock(Gate)
        {
            var next=candidate.Copy();
            current?.Dispose();current=next;RemoteDomainSession.controller=dc;
        }
        return dc;
    }
    public static void Clear()
    {
        lock(Gate){current?.Dispose();current=null;controller=null;}
    }
}
