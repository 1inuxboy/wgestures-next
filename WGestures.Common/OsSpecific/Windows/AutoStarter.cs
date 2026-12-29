// WGestures Next — Modified 2026-12-29: Atomic temp-shortcut creation with read-back verification and fully-qualified/long-path normalization.
// Based on WGestures by YingDev (GNU GPL v2.0, see LICENSE).

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WGestures.Common.OsSpecific.Windows
{
    public static class AutoStarter
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathName(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);

        static string MakeShortcutPath(string identifier)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), identifier + ".lnk");
        }

        public static bool ShortcutExists(string identifier)
        {
            return File.Exists(MakeShortcutPath(identifier));
        }

        public static void Register(string identifier, string appPath)
        {
            var shortcutPath = MakeShortcutPath(identifier);
            CreateShortcut(shortcutPath, appPath);

            // Clean up legacy Run registry entry only after shortcut creation succeeds.
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    key?.DeleteValue(identifier, throwOnMissingValue: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        public static void Unregister(string identifier)
        {
            var shortcutPath = MakeShortcutPath(identifier);
            if (File.Exists(shortcutPath))
            {
                File.Delete(shortcutPath);
            }

            //ensure removing registry item added in older versions
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                key?.DeleteValue(identifier, throwOnMissingValue: false);
            }
        }

        public static bool IsRegistered(string identifier, string appPath)
        {
            return IsShortcutRegistered(MakeShortcutPath(identifier), appPath);
        }

        public static bool EnsureRegistered(string identifier, string appPath)
        {
            if (IsRegistered(identifier, appPath))
            {
                return false;
            }

            Register(identifier, appPath);
            return true;
        }

        public static bool IsShortcutRegistered(string shortcutPath, string appPath)
        {
            if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
            {
                return false;
            }

            if (!TryReadShortcut(shortcutPath, out var targetPath, out var workingDirectory))
            {
                return false;
            }

            return IsShortcutMatchingTarget(targetPath, workingDirectory, appPath);
        }

        public static bool EnsureShortcutRegistered(string shortcutPath, string appPath)
        {
            return EnsureShortcutRegistered(shortcutPath, appPath, TryWriteShortcutFile);
        }

        internal static bool EnsureShortcutRegistered(
            string shortcutPath,
            string appPath,
            Func<string, string, bool> shortcutWriter)
        {
            if (IsShortcutRegistered(shortcutPath, appPath))
            {
                return false;
            }

            CreateShortcutAtomic(shortcutPath, appPath, shortcutWriter);
            return true;
        }

        public static bool IsShortcutMatchingTarget(string shortcutTargetPath, string shortcutWorkingDirectory, string expectedAppPath)
        {
            var expectedTarget = NormalizePath(expectedAppPath);
            if (expectedTarget == null)
            {
                return false;
            }

            var actualTarget = NormalizePath(shortcutTargetPath);
            if (actualTarget == null || !string.Equals(actualTarget, expectedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var expectedWorkingDir = NormalizePath(Path.GetDirectoryName(expectedTarget));
            if (expectedWorkingDir == null)
            {
                return true;
            }

            var actualWorkingDir = NormalizePath(shortcutWorkingDirectory);
            return actualWorkingDir != null &&
                   string.Equals(actualWorkingDir, expectedWorkingDir, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsFullyQualifiedWindowsPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var trimmed = path.Trim();
            if (trimmed.Length < 3)
            {
                return false;
            }

            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            {
                var rest = trimmed.Substring(2);
                var sep = rest.IndexOfAny(new[] { '\\', '/' });
                return sep > 0 && sep + 1 < rest.Length;
            }

            var drive = trimmed[0];
            var isLetter = (drive >= 'A' && drive <= 'Z') || (drive >= 'a' && drive <= 'z');
            return isLetter && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/');
        }

        public static string NormalizePath(string path)
        {
            if (!IsFullyQualifiedWindowsPath(path))
            {
                return null;
            }

            try
            {
                var fullPath = Path.GetFullPath(path.Trim());
                fullPath = TryExpandLongPath(fullPath);

                var root = Path.GetPathRoot(fullPath);
                if (!string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
                {
                    fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                return fullPath;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string TryExpandLongPath(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return fullPath;
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath)) return fullPath;

            try
            {
                var buffer = new StringBuilder(Math.Max(260, fullPath.Length + 64));
                var len = GetLongPathName(fullPath, buffer, (uint)buffer.Capacity);
                if (len > buffer.Capacity)
                {
                    buffer.EnsureCapacity((int)len + 1);
                    len = GetLongPathName(fullPath, buffer, (uint)buffer.Capacity);
                }

                if (len > 0 && len < buffer.Capacity)
                {
                    return buffer.ToString();
                }
            }
            catch
            {
                // Keep original fullPath if GetLongPathName is unavailable.
            }

            return fullPath;
        }

        public static bool TryReadShortcut(string shortcutPath, out string targetPath, out string workingDirectory)
        {
            targetPath = null;
            workingDirectory = null;

            if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
            {
                return false;
            }

            object shellObj = null;
            object shortcutObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;

                shellObj = Activator.CreateInstance(shellType);
                dynamic shell = shellObj;
                shortcutObj = shell.CreateShortcut(shortcutPath);
                dynamic shortcut = shortcutObj;

                targetPath = shortcut.TargetPath as string;
                workingDirectory = shortcut.WorkingDirectory as string;
                return true;
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                return false;
            }
            finally
            {
                if (shortcutObj != null && Marshal.IsComObject(shortcutObj)) Marshal.ReleaseComObject(shortcutObj);
                if (shellObj != null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
            }
        }

        public static void CreateShortcut(string shortcutPath, string targetFileLocation)
        {
            CreateShortcutAtomic(shortcutPath, targetFileLocation, TryWriteShortcutFile);
        }

        internal static void CreateShortcutAtomic(
            string shortcutPath,
            string targetFileLocation,
            Func<string, string, bool> shortcutWriter)
        {
            if (string.IsNullOrWhiteSpace(shortcutPath))
            {
                throw new ArgumentException("Shortcut path must not be empty.", nameof(shortcutPath));
            }

            var normalizedTarget = NormalizePath(targetFileLocation);
            if (normalizedTarget == null)
            {
                throw new ArgumentException("Target executable path must be a fully qualified path.", nameof(targetFileLocation));
            }

            if (shortcutWriter == null)
            {
                throw new ArgumentNullException(nameof(shortcutWriter));
            }

            var dir = Path.GetDirectoryName(Path.GetFullPath(shortcutPath));
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var baseName = Path.GetFileNameWithoutExtension(shortcutPath);
            var tempShortcutPath = Path.Combine(
                dir ?? string.Empty,
                baseName + "." + Guid.NewGuid().ToString("N") + ".tmp.lnk");

            try
            {
                if (!shortcutWriter(tempShortcutPath, normalizedTarget))
                {
                    throw new IOException("无法写入开机自启快捷方式临时文件：" + tempShortcutPath);
                }

                if (!IsShortcutRegistered(tempShortcutPath, normalizedTarget))
                {
                    throw new IOException("写入开机自启快捷方式后读回校验失败：" + tempShortcutPath);
                }

                if (File.Exists(shortcutPath))
                {
                    File.Replace(tempShortcutPath, shortcutPath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempShortcutPath, shortcutPath);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tempShortcutPath))
                    {
                        File.Delete(tempShortcutPath);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        private static bool TryWriteShortcutFile(string shortcutPath, string targetFileLocation)
        {
            object shellObj = null;
            object shortcutObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;

                shellObj = Activator.CreateInstance(shellType);
                dynamic shell = shellObj;
                shortcutObj = shell.CreateShortcut(shortcutPath);
                dynamic shortcut = shortcutObj;

                shortcut.TargetPath = targetFileLocation;
                var workingDir = Path.GetDirectoryName(targetFileLocation);
                if (!string.IsNullOrEmpty(workingDir))
                {
                    shortcut.WorkingDirectory = workingDir;
                }
                shortcut.Save();
                return File.Exists(shortcutPath);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                return false;
            }
            finally
            {
                if (shortcutObj != null && Marshal.IsComObject(shortcutObj)) Marshal.ReleaseComObject(shortcutObj);
                if (shellObj != null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
            }
        }
    }
}
