// Explo, MIT License. See LICENSE.
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Explo.Indexer;

namespace Explo.Platform.Windows;

/// <summary>Leaves a file to administrators and the system: a program with normal rights cannot open it.</summary>
[SupportedOSPlatform("windows")]
public sealed class AdminOnlyFile : IPrivateFile
{
    public void AdministratorsOnly(string path)
    {
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl, AccessControlType.Allow));
        // Its own user may still replace or delete it, without reading what is in it.
        using var me = WindowsIdentity.GetCurrent();
        acl.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.Delete | FileSystemRights.ReadAttributes | FileSystemRights.WriteAttributes | FileSystemRights.Synchronize, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(acl);
    }
}
