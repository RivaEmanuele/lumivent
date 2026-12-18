using System.Security.AccessControl;
using System.Security.Principal;

namespace Lumivent.Core.Fans;

/// <summary>
/// Protegge la cartella della configurazione (%ProgramData%\Lumivent).
/// I permessi predefiniti di ProgramData permettono a qualsiasi utente di creare file e cartelle:
/// un altro utente del PC potrebbe preparare un config.json con curve troppo deboli prima che
/// Lumivent crei il suo. Qui la cartella e tutto il suo contenuto passano agli Amministratori:
/// SYSTEM e Amministratori controllo completo, Utenti sola lettura.
/// Richiede i privilegi di amministratore (servizio o CLI elevata); altrimenti non fa nulla.
/// </summary>
public static class DataDirectorySecurity
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static DirectorySecurity Expected()
    {
        var ds = new DirectorySecurity();
        ds.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        ds.SetOwner(Admins);
        const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        ds.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        ds.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        ds.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
        return ds;
    }

    /// <summary>Crea (se manca) e protegge la cartella. Restituisce false se mancano i privilegi.</summary>
    public static bool Apply(string directory)
    {
        try
        {
            var dir = new DirectoryInfo(directory);
            if (!dir.Exists) dir.Create(Expected());
            else dir.SetAccessControl(Expected());

            foreach (var file in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            {
                // Proprietario Amministratori e solo permessi ereditati dalla cartella:
                // eventuali permessi aggiunti da altri utenti vengono tolti.
                if (file is FileInfo fi)
                {
                    var fs = new FileSecurity();
                    fs.SetOwner(Admins);
                    fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    fi.SetAccessControl(fs);
                }
                else if (file is DirectoryInfo di)
                {
                    var ds = new DirectorySecurity();
                    ds.SetOwner(Admins);
                    ds.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    di.SetAccessControl(ds);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException)
        {
            return false;
        }
    }
}
