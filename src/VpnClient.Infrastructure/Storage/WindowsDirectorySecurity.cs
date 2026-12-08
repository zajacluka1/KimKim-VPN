using System.Security.AccessControl;
using System.Security.Principal;

namespace VpnClient.Infrastructure.Storage;

/// <summary>
/// Ужесточение ACL служебных каталогов: доступ только SYSTEM и администраторам
/// (ревью: config.json движка с секретами не должен быть читаем остальными
/// локальными пользователями через дефолты ProgramData).
/// </summary>
public static class WindowsDirectorySecurity
{
    public static void RestrictToSystemAndAdministrators(string path)
    {
        Directory.CreateDirectory(path);

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false); // срезать наследование
        foreach (var sid in new[]
                 {
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                 })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        new DirectoryInfo(path).SetAccessControl(security);
    }
}
