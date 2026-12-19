using System.Security.AccessControl;
using System.Security.Principal;
using WinSteady.Core;
namespace WinSteady.Windows;

// A read-only copy of the saved settings, so a normal window can show them. Only administrators and SYSTEM may write it.
public static class Shared
{
    static string Folder => Path.Combine(Install.Data, "Shared");
    static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings? Read()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            SecureStore.CheckPath(FilePath);
            using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is 0 or > 64 * 1024) return null;
            using var reader = new StreamReader(file);
            var value = Wire.Read<Settings>(reader.ReadToEnd());
            value.Validate();
            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }

    // Administrator or SYSTEM, holding the store lock: mirrors the saved settings.
    internal static void Publish(SecureStore store)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        if (!Directory.Exists(Folder))
        {
            var folder = new DirectorySecurity();
            folder.SetAccessRuleProtection(true, false);
            folder.SetOwner(admins);
            foreach (var sid in new[] { admins, system })
                folder.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            folder.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(Folder).Create(folder);
        }
        Install.Trusted(Folder);
        byte[] settings = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(store.Read<Settings>("settings.json"), Wire.Options);
        FileSecurity Rules()
        {
            var rules = new FileSecurity();
            rules.SetAccessRuleProtection(true, false);
            rules.SetOwner(admins);
            rules.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            rules.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            rules.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read, AccessControlType.Allow));
            return rules;
        }
        // A fresh file each time, so no handle opened earlier remains a writer.
        string temp = Path.Combine(Folder, Guid.NewGuid() + ".new");
        try
        {
            File.WriteAllBytes(temp, settings);
            new FileInfo(temp).SetAccessControl(Rules());
            File.Move(temp, FilePath, overwrite: true);
        }
        finally { File.Delete(temp); }
        VerifyRules(new FileInfo(FilePath).GetAccessControl(), Rules());
        // Older versions let a chosen account write requests here.
        string requests = Path.Combine(Folder, "request.json");
        if (File.Exists(requests)) { SecureStore.CheckPath(requests); File.Delete(requests); }
    }

    internal static void VerifyRules(FileSecurity actual, FileSecurity expected)
    {
        static Dictionary<SecurityIdentifier, FileSystemRights> Rights(FileSecurity acl)
        {
            var result = new Dictionary<SecurityIdentifier, FileSystemRights>();
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow || rule.IsInherited ||
                    rule.PropagationFlags != PropagationFlags.None) throw new UnauthorizedAccessException();
                var sid = (SecurityIdentifier)rule.IdentityReference;
                result[sid] = result.GetValueOrDefault(sid) | rule.FileSystemRights;
            }
            return result;
        }
        var have = Rights(actual);
        var want = Rights(expected);
        if (actual.GetOwner(typeof(SecurityIdentifier)) != expected.GetOwner(typeof(SecurityIdentifier)) ||
            !actual.AreAccessRulesProtected || have.Count != want.Count || want.Any(x => have.GetValueOrDefault(x.Key) != x.Value))
            throw new UnauthorizedAccessException("Shared permissions did not match the requested policy.");
    }
}
