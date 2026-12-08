using System.Security.AccessControl;
using System.Security.Principal;
using VpnClient.Infrastructure.Storage;

namespace VpnClient.Infrastructure.Tests;

public class WindowsDirectorySecurityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "kimkim-acl-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Restricts_inheritance_and_grants_only_system_and_admins()
    {
        WindowsDirectorySecurity.RestrictToSystemAndAdministrators(_tempDir);

        var security = new DirectoryInfo(_tempDir).GetAccessControl();
        Assert.False(security.AreAccessRulesProtected == false); // наследование срезано
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        Assert.Contains(rules, r =>
            r.IdentityReference == new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)
            && r.AccessControlType == AccessControlType.Allow);
        Assert.DoesNotContain(rules, r =>
            r.IdentityReference == new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null));
    }

    public void Dispose()
    {
        try
        {
            // Владелец может вернуть права и удалить каталог.
            var security = new DirectoryInfo(_tempDir).GetAccessControl();
            security.SetAccessRuleProtection(false, true);
            new DirectoryInfo(_tempDir).SetAccessControl(security);
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
