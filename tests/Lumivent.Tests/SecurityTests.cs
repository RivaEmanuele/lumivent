using System.Security.AccessControl;
using System.Security.Principal;
using Lumivent.Core.Fans;

namespace Lumivent.Tests;

public class SecurityTests
{
    [Fact]
    public void Cartella_configurazione_utenti_solo_lettura()
    {
        var ds = DataDirectorySecurity.Expected();
        Assert.True(ds.AreAccessRulesProtected); // nessun permesso ereditato da ProgramData
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), ds.GetOwner(typeof(SecurityIdentifier)));

        var rules = ds.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var userRule = Assert.Single(rules, r => r.IdentityReference.Equals(users));
        Assert.Equal(AccessControlType.Allow, userRule.AccessControlType);
        Assert.Equal(0, (int)(userRule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)));

        // Nessun altro (es. "Utenti autenticati", "Everyone", CREATOR OWNER) ha permessi.
        var allowed = new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.BuiltinUsersSid }
            .Select(t => new SecurityIdentifier(t, null)).ToList();
        Assert.All(rules, r => Assert.Contains(r.IdentityReference, allowed));
    }
}
