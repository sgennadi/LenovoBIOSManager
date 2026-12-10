namespace LenovoBiosManager.Core;

// Non-secret identity and exact DNS target scope.
public sealed record RemoteDomainAccount
{
    public string Domain{get;}
    public string Login{get;}
    public string LdapUser{get;}
    public string LdapDomain{get;}
    private RemoteDomainAccount(string domain,string login,string ldapUser,string ldapDomain)
    {Domain=domain;Login=login;LdapUser=ldapUser;LdapDomain=ldapDomain;}
    public static RemoteDomainAccount Parse(string domain,string user)
    {
        domain=domain.Trim().ToLowerInvariant();user=user.Trim();
        if(!DirectoryInventoryPolicy.ValidFqdn(domain)||user.Length is <1 or >256||
            user.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))
            throw new ArgumentException("Enter the AD DNS domain and a domain user name.");
        static bool ValidUser(string value)=>value.Length is >0 and <=128&&
            !value.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||"\\/[]:;|=,+*?<>@\"".Contains(c));
        if(user.Contains('\\'))
        {
            string[] parts=user.Split('\\');
            if(parts.Length!=2||!DirectoryInventoryPolicy.ValidLabel(parts[0])||!ValidUser(parts[1]))
                throw new ArgumentException("Enter DOMAIN\\user, user@domain or a short user name.");
            return new(domain,user,parts[1],parts[0]);
        }
        if(user.Contains('@'))
        {
            string[] parts=user.Split('@');
            if(parts.Length!=2||!ValidUser(parts[0])||!DirectoryInventoryPolicy.ValidFqdn(parts[1]))
                throw new ArgumentException("Enter a valid user principal name.");
            return new(domain,user,user,"");
        }
        if(!ValidUser(user))throw new ArgumentException("Invalid user name.");
        return new(domain,user+"@"+domain,user,domain);
    }
    public bool Allows(string target)=>DirectoryInventoryPolicy.ValidFqdn(target)&&
        target[(target.IndexOf('.')+1)..].Equals(Domain,StringComparison.OrdinalIgnoreCase);
}
