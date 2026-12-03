using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Linq;

namespace System_Monitor.Services
{
    internal sealed record HelperAclRule(IdentityReference? Identity, FileSystemRights Rights,
        InheritanceFlags InheritanceFlags, PropagationFlags PropagationFlags, AccessControlType AccessControlType);

    internal sealed record HelperAclViolation(string? Sid, FileSystemRights Rights, string Reason);

    internal static class CpuTemperatureHelperAclPolicy
    {
        private static readonly uint MutationMask =
            // Write and Modify are composite masks that also include read bits; their
            // mutating component bits are represented by the individual rights below.
            (uint)(FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership | FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories |
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes) | 0x40000000u | 0x10000000u;

        internal static bool TryGetViolation(IEnumerable<HelperAclRule> rules, out HelperAclViolation? violation)
        {
            foreach (var rule in rules)
            {
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                    continue;
                // Deny ACEs cannot grant write access, so they are deliberately ignored.
                if (rule.AccessControlType == AccessControlType.Deny)
                    continue;
                if (rule.Identity is not SecurityIdentifier sid)
                {
                    violation = new HelperAclViolation(null, rule.Rights, "non-SID identity");
                    return true;
                }
                if ((unchecked((uint)rule.Rights) & MutationMask) == 0)
                    continue;
                if (sid.Value == "S-1-5-32-544" || sid.Value == "S-1-5-18" ||
                    sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")
                    continue;
                violation = new HelperAclViolation(sid.Value, rule.Rights, "non-administrator mutation rule");
                return true;
            }
            violation = null;
            return false;
        }
    }

    internal sealed class CpuTemperatureHelperPathCheckException : IOException
    {
        internal CpuTemperatureHelperPathCheckException(string path, string check, string message,
            int? nativeErrorCode = null, string? sid = null, FileSystemRights? rights = null, Exception? inner = null)
            : base(message, inner)
        { PathChecked = path; Check = check; NativeErrorCode = nativeErrorCode; Sid = sid; Rights = rights; }
        internal string PathChecked { get; }
        internal string Check { get; }
        internal int? NativeErrorCode { get; }
        internal string? Sid { get; }
        internal FileSystemRights? Rights { get; }
    }

    internal interface IHelperLocationProbe
    {
        bool IsReparsePoint(string path);
        bool AllowsNonAdministratorMutation(string path, out HelperAclViolation? violation);
        Stream OpenImageReadLocked(string path);
    }

    internal sealed class VerifiedHelperImage : IDisposable
    {
        internal VerifiedHelperImage(string path, Stream imageLock)
        {
            Path = path;
            ImageLock = imageLock;
        }

        internal string Path { get; }
        internal Stream ImageLock { get; }
        public void Dispose() => ImageLock.Dispose();
    }

    internal sealed class CpuTemperatureHelperPathPolicy
    {
        private readonly string _programFiles;
        private readonly IHelperLocationProbe _probe;

        internal CpuTemperatureHelperPathPolicy(string programFiles, IHelperLocationProbe probe)
        {
            if (string.IsNullOrWhiteSpace(programFiles))
                throw new InvalidOperationException("Program Files location is unavailable.");
            _programFiles = Path.GetFullPath(programFiles).TrimEnd(Path.DirectorySeparatorChar);
            _probe = probe;
        }

        internal VerifiedHelperImage VerifyAndLock()
        {
            var directory = Path.Combine(_programFiles, "SystemMonitor", "CpuTempHelper");
            var executable = Path.Combine(directory, "SystemMonitor.CpuTempHelper.exe");
            var fullPath = Path.GetFullPath(executable);
            if (!fullPath.StartsWith(_programFiles + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new CpuTemperatureHelperPathCheckException(fullPath, "path containment", "Helper path is outside Program Files.");

            Stream imageLock;
            try { imageLock = _probe.OpenImageReadLocked(fullPath); }
            catch (Exception ex)
            {
                var nativeError = ex is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode : (int?)null;
                throw new CpuTemperatureHelperPathCheckException(fullPath, "image lock", "Could not lock helper image for reading.", nativeError, inner: ex);
            }
            try
            {
                var current = fullPath;
                while (current.StartsWith(_programFiles, StringComparison.OrdinalIgnoreCase))
                {
                    bool isReparsePoint;
                    try { isReparsePoint = _probe.IsReparsePoint(current); }
                    catch (Exception ex) { throw new CpuTemperatureHelperPathCheckException(current, "reparse check", "Could not inspect helper path for reparse points.", inner: ex); }
                    if (isReparsePoint)
                        throw new CpuTemperatureHelperPathCheckException(current, "reparse point", "Helper path contains a reparse point.");
                    bool hasMutationRule;
                    HelperAclViolation? violation;
                    try { hasMutationRule = _probe.AllowsNonAdministratorMutation(current, out violation); }
                    catch (Exception ex) { throw new CpuTemperatureHelperPathCheckException(current, "ACL check", "Could not inspect helper path ACL.", inner: ex); }
                    if (hasMutationRule)
                        throw new CpuTemperatureHelperPathCheckException(current, violation?.Reason ?? "ACL evaluation",
                            "Helper path grants non-administrator mutation rights.", sid: violation?.Sid, rights: violation?.Rights);
                    if (string.Equals(current, _programFiles, StringComparison.OrdinalIgnoreCase))
                        break;
                    current = Path.GetDirectoryName(current) ?? throw new InvalidOperationException("Helper path is incomplete.");
                }
                return new VerifiedHelperImage(fullPath, imageLock);
            }
            catch { imageLock.Dispose(); throw; }
        }
    }

    internal sealed class WindowsHelperLocationProbe : IHelperLocationProbe
    {
        public bool IsReparsePoint(string path) =>
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        public bool AllowsNonAdministratorMutation(string path, out HelperAclViolation? violation)
        {
            AuthorizationRuleCollection rules = File.Exists(path)
                ? new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                : new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));

            var pureRules = rules.Cast<FileSystemAccessRule>().Select(rule => new HelperAclRule(
                rule.IdentityReference, rule.FileSystemRights, rule.InheritanceFlags, rule.PropagationFlags, rule.AccessControlType));
            return CpuTemperatureHelperAclPolicy.TryGetViolation(pureRules, out violation);
        }

        public Stream OpenImageReadLocked(string path)
        {
            // CreateFile share flags: FILE_SHARE_READ=0x1, FILE_SHARE_WRITE=0x2, FILE_SHARE_DELETE=0x4.
            var handle = CreateFile(path, 0x80000000, 0x00000001, IntPtr.Zero, 3, 0x00000080, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new System.ComponentModel.Win32Exception(error);
            }
            return new FileStream(handle, FileAccess.Read);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string path, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
    }
}
