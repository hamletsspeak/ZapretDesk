using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ProtectedFlowseal {
    static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier SystemAccount = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier Readers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
    const string Manifest = "verified.sha256";
    const FileSystemRights WriteRights = FileSystemRights.Write | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    internal static string Root {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ZapretDesk", "Flowseal"); }
    }

    internal readonly string DirectoryPath, Version;

    ProtectedFlowseal(string folder, string version) {
        DirectoryPath = folder;
        Version = version;
    }

    internal static bool ValidVersion(string version) {
        return Regex.IsMatch(version ?? "", @"\A[vV]?\d[0-9A-Za-z._-]{0,62}\z", RegexOptions.CultureInvariant) &&
            !version.EndsWith(".", StringComparison.Ordinal);
    }

    internal static async Task<ProtectedFlowseal> Get(string version, CancellationToken token) {
        if (!ValidVersion(version)) throw new InvalidOperationException("Сначала загрузите выпуск Flowseal в разделе «Обновления».");
        EnsureDirectory(Path.GetDirectoryName(Root));
        EnsureDirectory(Root);
        string package = Path.Combine(Root, "release-" + version);
        foreach (string candidate in new[] { package }.Concat(Directory.EnumerateDirectories(Root, "release-" + version + "-repair-*"))) {
            if (!Directory.Exists(candidate)) continue;
            try { return Open(candidate, version); }
            catch (IOException) {}
            catch (InvalidDataException) {}
            catch (UnauthorizedAccessException) {}
        }

        string stage = CreateStage("incoming");
        try {
            await Flowseal.FetchVerified(version, stage, token).ConfigureAwait(false);
            string contents = Path.Combine(stage, "contents");
            string profiles = Flowseal.Profiles(contents);
            if (profiles == null) throw new InvalidDataException("Проверенный архив не содержит WinWS и стратегий.");
            var files = Files(profiles).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            File.WriteAllLines(Path.Combine(profiles, Manifest), files.Select(path =>
                HashFile(path) + " " + path.Substring(profiles.Length + 1)), Encoding.UTF8);
            ProtectTree(profiles);
            token.ThrowIfCancellationRequested();
            string target = Directory.Exists(package) ? package + "-repair-" + Guid.NewGuid().ToString("N") : package;
            try { Directory.Move(profiles, target); }
            catch (IOException) {
                if (!Directory.Exists(target)) throw;
                return Open(target, version);
            }
            return Open(target, version);
        } finally { RemoveStage(stage); }
    }

    internal static ProtectedFlowseal Open(string folder, string version) {
        if (!ValidVersion(version) || !string.Equals(Path.GetDirectoryName(folder), Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь к установленному пакету Flowseal недопустим.");
        string name = Path.GetFileName(folder);
        if (!string.Equals(name, "release-" + version, StringComparison.OrdinalIgnoreCase) &&
            !name.StartsWith("release-" + version + "-repair-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Каталог не соответствует версии Flowseal.");
        VerifyDirectory(Path.GetDirectoryName(Root));
        VerifyDirectory(Root);
        VerifyDirectory(folder);

        string manifest = Path.Combine(folder, Manifest);
        VerifyFile(manifest);
        var files = Files(folder, verifyAccess: true).Where(path => path != manifest)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => HashFile(path) + " " + path.Substring(folder.Length + 1));
        if (!File.ReadAllLines(manifest).SequenceEqual(files, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Файлы пакета Flowseal изменились. Восстановите выпуск через Zapret Desk.");
        return new ProtectedFlowseal(folder, version);
    }

    internal static string CreateStage(string purpose) {
        string folder = Path.Combine(Root, purpose + "-" + Guid.NewGuid().ToString("N"));
        EnsureDirectory(folder);
        return folder;
    }

    internal static void RemoveStage(string path) {
        if (!string.Equals(Path.GetDirectoryName(path), Root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) return;
        try { VerifyDirectory(path); Directory.Delete(path, true); }
        catch (IOException) {}
        catch (InvalidDataException) {}
        catch (UnauthorizedAccessException) {}
    }

    internal static void VerifyRoot() {
        VerifyDirectory(Path.GetDirectoryName(Root));
        VerifyDirectory(Root);
    }

    internal static void VerifyDirectory(string path) {
        var info = new DirectoryInfo(path);
        CheckAttributes(info);
        VerifyAcl(GetAcl(info));
    }

    internal static void VerifyFile(string path) {
        var info = new FileInfo(path);
        CheckAttributes(info);
        VerifyAcl(GetAcl(info));
    }

    internal static void CheckAttributes(FileSystemInfo path) {
        if (!path.Exists || (path.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Недоступный путь или ссылка в защищённом каталоге: " + path.Name);
    }

    static void VerifyAcl(FileSystemSecurity acl) {
        var owner = (SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier));
        if (!IsTrusted(owner) || acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                (rule.FileSystemRights & WriteRights) != 0 && !IsTrusted((SecurityIdentifier)rule.IdentityReference)))
            throw new UnauthorizedAccessException("Недопустимые права доступа к защищённому каталогу Zapret Desk.");
    }

    static bool IsTrusted(SecurityIdentifier sid) { return Administrators.Equals(sid) || SystemAccount.Equals(sid); }

    internal static void EnsureDirectory(string path) {
        if (!Directory.Exists(path)) {
            var security = new DirectorySecurity();
            SetAcl(security, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
            byte[] binary = security.GetSecurityDescriptorBinaryForm();
            var pin = GCHandle.Alloc(binary, GCHandleType.Pinned);
            try {
                var attributes = new SecurityAttributes {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)), Descriptor = pin.AddrOfPinnedObject()
                };
                if (!CreateDirectory(path, ref attributes)) {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 183) throw new Win32Exception(error);
                }
            } finally { pin.Free(); }
        }
        VerifyDirectory(path);
    }

    static void SetAcl(FileSystemSecurity security, InheritanceFlags inherit, bool readers = true) {
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(true, false);
        security.SetAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl,
            inherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetAccessRule(new FileSystemAccessRule(SystemAccount, FileSystemRights.FullControl,
            inherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetAccessRule(new FileSystemAccessRule(Readers, readers ? FileSystemRights.ReadAndExecute : FileSystemRights.ReadAttributes,
            inherit, PropagationFlags.None, AccessControlType.Allow));
    }

    internal static void ProtectFile(FileInfo file, bool readers) {
        CheckAttributes(file);
        var security = new FileSecurity();
        SetAcl(security, InheritanceFlags.None, readers);
        file.SetAccessControl(security);
    }

    internal static void ProtectTree(string path) {
        var folder = new DirectoryInfo(path);
        CheckAttributes(folder);
        var security = new DirectorySecurity();
        SetAcl(security, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        folder.SetAccessControl(security);
        foreach (var file in folder.EnumerateFiles()) ProtectFile(file, true);
        foreach (var child in folder.EnumerateDirectories()) ProtectTree(child.FullName);
    }

    static FileSystemSecurity GetAcl(DirectoryInfo folder) {
        return folder.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
    }

    static FileSystemSecurity GetAcl(FileInfo file) {
        return file.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
    }

    static System.Collections.Generic.IEnumerable<string> Files(string folder, bool verifyAccess = false) {
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles()) {
            CheckAttributes(file);
            if (verifyAccess) VerifyAcl(GetAcl(file));
            yield return file.FullName;
        }
        foreach (var directory in new DirectoryInfo(folder).EnumerateDirectories()) {
            CheckAttributes(directory);
            if (verifyAccess) VerifyAcl(GetAcl(directory));
            foreach (string path in Files(directory.FullName, verifyAccess)) yield return path;
        }
    }

    internal static string HashText(string value) {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
    }

    static string HashFile(string path) {
        using (var sha = SHA256.Create())
        using (var file = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes {
        internal int Length;
        internal IntPtr Descriptor;
        internal int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectory(string path, ref SecurityAttributes attributes);
}
