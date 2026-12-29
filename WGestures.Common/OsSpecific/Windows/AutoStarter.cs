using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WGestures.Common.OsSpecific.Windows
{
    public static class AutoStarter
    {
        //private const string RunLocation = @"Software\Microsoft\Windows\CurrentVersion\Run";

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
            Unregister(identifier);
            CreateShortcut(MakeShortcutPath(identifier), appPath);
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
            if (IsShortcutRegistered(shortcutPath, appPath))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(shortcutPath) && File.Exists(shortcutPath))
            {
                File.Delete(shortcutPath);
            }

            CreateShortcut(shortcutPath, appPath);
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

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                var fullPath = Path.GetFullPath(path.Trim());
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
            object shellObj = null;
            object shortcutObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;

                shellObj = Activator.CreateInstance(shellType);
                dynamic shell = shellObj;
                shortcutObj = shell.CreateShortcut(shortcutPath);
                dynamic shortcut = shortcutObj;

                shortcut.TargetPath = targetFileLocation;                 // The path of the file that will launch when the shortcut is run
                var workingDir = Path.GetDirectoryName(targetFileLocation);
                if (!string.IsNullOrEmpty(workingDir))
                {
                    shortcut.WorkingDirectory = workingDir;
                }
                shortcut.Save();
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                //may be intercepted by 360 etc. ignore...
            }
            finally
            {
                if (shortcutObj != null && Marshal.IsComObject(shortcutObj)) Marshal.ReleaseComObject(shortcutObj);
                if (shellObj != null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
            }
        }
    }
}
