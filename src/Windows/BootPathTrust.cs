using System.Security.AccessControl;
using System.Security.Principal;

namespace LenovoBiosManager.Windows;

internal static class BootPathTrust
{
    // Conservative ACL test for the first live pilot. Deny ACEs are not used
    // to excuse any untrusted allow ACE. No ACL changes are made.
    private static readonly HashSet<string> TrustedOwners=new(StringComparer.Ordinal)
    {
        "S-1-5-18", "S-1-5-32-544",
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
    };

    internal static void RequireTrusted(string directory,params string[] fileNames)=>
        VerifyPath(directory,true,fileNames);

    // Only for exclusive creation of a NEW directory with a protected ACL.
    // ProgramData may permit ordinary users to create their own children.
    // They must never be able to replace/delete our new protected child.
    internal static void RequireTrustedCreationParent(string directory)=>
        VerifyPath(directory,false,[]);

    private static void VerifyPath(string directory,bool protectLeafContents,string[] fileNames)
    {
        const FileSystemRights fileMutation=FileSystemRights.WriteData|FileSystemRights.AppendData|
            FileSystemRights.WriteExtendedAttributes|FileSystemRights.WriteAttributes|
            FileSystemRights.Delete|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
        const FileSystemRights ancestorMutation=FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
            FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;

        void Verify(FileSystemSecurity acl,FileSystemRights prohibited,string path)
        {
            var owner=acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if(owner is null||!TrustedOwners.Contains(owner.Value))
                throw new UnauthorizedAccessException($"Untrusted owner: {path}");
            // A null DACL grants full access, and is not equivalent to an empty DACL.
            var raw=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
            if(raw.DiscretionaryAcl is null)
                throw new UnauthorizedAccessException($"Null DACL: {path}");
            foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            {
                if(rule.AccessControlType!=AccessControlType.Allow||
                    (rule.PropagationFlags&PropagationFlags.InheritOnly)!=0)continue;
                if(rule.IdentityReference is not SecurityIdentifier sid||
                    (!TrustedOwners.Contains(sid.Value)&&(rule.FileSystemRights&prohibited)!=0))
                    throw new UnauthorizedAccessException($"Untrusted write/delete/ACL permission: {path}");
            }
        }
        var leaf=new DirectoryInfo(directory);
        for(DirectoryInfo? dir=leaf;dir is not null;dir=dir.Parent)
        {
            if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new UnauthorizedAccessException($"Missing or reparse-point directory: {dir.FullName}");
            Verify(dir.GetAccessControl(AccessControlSections.Owner|AccessControlSections.Access),
                protectLeafContents&&dir.FullName==leaf.FullName?fileMutation|ancestorMutation:ancestorMutation,dir.FullName);
        }
        foreach(string name in fileNames)
        {
            var f=new FileInfo(Path.Combine(directory,name));
            if(!f.Exists||(f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Offline))!=0)
                throw new UnauthorizedAccessException($"Missing, encrypted, offline or reparse-point file: {name}");
            Verify(f.GetAccessControl(AccessControlSections.Owner|AccessControlSections.Access),fileMutation,f.FullName);
        }
    }
}
