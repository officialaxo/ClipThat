using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ClipThat.Core;

/// <summary>
/// The connection between the window and the engine. Only the same Windows user gets in, also when one of the two runs as
/// administrator, which .NET's own option for this doesn't allow.
/// </summary>
public static class AppPipe
{
    private static SecurityIdentifier User { get { using var me = WindowsIdentity.GetCurrent(); return me.User!; } }

    public static NamedPipeServerStream Listen()
    {
        var security = new PipeSecurity();
        security.SetOwner(User);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(User, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(AppPaths.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    /// <summary>False when another user made a pipe with this name.</summary>
    public static bool IsOurs(PipeStream pipe) => User.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
}
