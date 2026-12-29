using System;
using System.IO;
using System.Runtime.InteropServices;
using WGestures.Common.OsSpecific.Windows;
using Xunit;

namespace WGestures.Tests
{
    public class AutoStarterTests : IDisposable
    {
        private readonly string _tempRoot;

        public AutoStarterTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "WGestures.AutoStarterTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup for temp test directory.
            }
        }

        [Fact]
        public void IsShortcutMatchingTarget_ExactPathAndWorkingDirectory_ReturnsTrue()
        {
            var appPath = @"C:\Apps\WGestures\WGestures.exe";
            var workingDir = @"C:\Apps\WGestures";

            Assert.True(AutoStarter.IsShortcutMatchingTarget(appPath, workingDir, appPath));
        }

        [Fact]
        public void IsShortcutMatchingTarget_CaseAndSeparatorDifferences_ReturnsTrue()
        {
            var expectedAppPath = @"C:\Apps\WGestures\WGestures.exe";
            var shortcutTarget = @"c:/apps/wgestures/./WGESTURES.EXE";
            var shortcutWorkingDir = @"c:\apps\WGESTURES\";

            Assert.True(AutoStarter.IsShortcutMatchingTarget(shortcutTarget, shortcutWorkingDir, expectedAppPath));
        }

        [Fact]
        public void IsShortcutMatchingTarget_TargetPathChanged_ReturnsFalse()
        {
            var oldAppPath = @"D:\OldPortable\WGestures\WGestures.exe";
            var oldWorkingDir = @"D:\OldPortable\WGestures";
            var newAppPath = @"E:\NewPortable\WGestures\WGestures.exe";

            Assert.False(AutoStarter.IsShortcutMatchingTarget(oldAppPath, oldWorkingDir, newAppPath));
        }

        [Fact]
        public void IsShortcutMatchingTarget_WorkingDirectoryMissing_ReturnsFalse()
        {
            var appPath = @"C:\Apps\WGestures\WGestures.exe";

            Assert.False(AutoStarter.IsShortcutMatchingTarget(appPath, null, appPath));
            Assert.False(AutoStarter.IsShortcutMatchingTarget(appPath, "", appPath));
            Assert.False(AutoStarter.IsShortcutMatchingTarget(appPath, "   ", appPath));
        }

        [Fact]
        public void IsShortcutMatchingTarget_WorkingDirectoryMismatch_ReturnsFalse()
        {
            var appPath = @"C:\Apps\WGestures\WGestures.exe";

            Assert.False(AutoStarter.IsShortcutMatchingTarget(appPath, @"C:\Apps\OtherDir", appPath));
        }

        [Fact]
        public void IsShortcutMatchingTarget_InvalidOrEmptyTarget_ReturnsFalse()
        {
            var appPath = @"C:\Apps\WGestures\WGestures.exe";

            Assert.False(AutoStarter.IsShortcutMatchingTarget(null, @"C:\Apps\WGestures", appPath));
            Assert.False(AutoStarter.IsShortcutMatchingTarget("", @"C:\Apps\WGestures", appPath));
            Assert.False(AutoStarter.IsShortcutMatchingTarget(appPath, @"C:\Apps\WGestures", null));
        }

        [Fact]
        public void NormalizePath_PreservesDriveRootAndTrimsSubdirectoryTrailingSlash()
        {
            Assert.Equal(@"C:\", AutoStarter.NormalizePath(@"C:\"));
            Assert.Equal(@"C:\Apps\WGestures", AutoStarter.NormalizePath(@"C:\Apps\WGestures\"));
            Assert.Equal(@"C:\Apps\WGestures", AutoStarter.NormalizePath(@"C:/Apps/Sub/../WGestures/"));
        }

        [Fact]
        public void IsShortcutRegistered_WhenShortcutMissing_ReturnsFalse()
        {
            var shortcutPath = Path.Combine(_tempRoot, "Missing.lnk");
            var appPath = CreateDummyExe("Current", "WGestures.exe");

            Assert.False(AutoStarter.IsShortcutRegistered(shortcutPath, appPath));
        }

        [Fact]
        public void IsShortcutRegistered_WhenShortcutMatchesAndWithCaseDifference_ReturnsTrue()
        {
            var shortcutPath = Path.Combine(_tempRoot, "WGestures.lnk");
            var appPath = CreateDummyExe("Current", "WGestures.exe");

            AutoStarter.CreateShortcut(shortcutPath, appPath);

            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, appPath));
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, appPath.ToUpperInvariant()));
        }

        [Fact]
        public void EnsureShortcutRegistered_WhenTargetPathChanged_RewritesShortcutToCurrentPath()
        {
            var shortcutPath = Path.Combine(_tempRoot, "WGestures.lnk");
            var oldExe = CreateDummyExe("OldDir", "WGestures.exe");
            var newExe = CreateDummyExe("NewDir", "WGestures.exe");

            AutoStarter.CreateShortcut(shortcutPath, oldExe);
            Assert.False(AutoStarter.IsShortcutRegistered(shortcutPath, newExe));

            var updated = AutoStarter.EnsureShortcutRegistered(shortcutPath, newExe);

            Assert.True(updated);
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, newExe));
            Assert.True(AutoStarter.TryReadShortcut(shortcutPath, out var actualTarget, out var actualWorkingDir));
            Assert.Equal(AutoStarter.NormalizePath(newExe), AutoStarter.NormalizePath(actualTarget), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(AutoStarter.NormalizePath(Path.GetDirectoryName(newExe)), AutoStarter.NormalizePath(actualWorkingDir), StringComparer.OrdinalIgnoreCase);

            // Second call should be a no-op once already synced.
            Assert.False(AutoStarter.EnsureShortcutRegistered(shortcutPath, newExe));
        }

        [Fact]
        public void EnsureShortcutRegistered_WhenWorkingDirectoryMissing_RewritesShortcutWithWorkingDirectory()
        {
            var shortcutPath = Path.Combine(_tempRoot, "WGestures.lnk");
            var appPath = CreateDummyExe("Current", "WGestures.exe");

            CreateRawShortcut(shortcutPath, appPath, workingDirectory: "");

            Assert.False(AutoStarter.IsShortcutRegistered(shortcutPath, appPath));

            var updated = AutoStarter.EnsureShortcutRegistered(shortcutPath, appPath);

            Assert.True(updated);
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, appPath));
            Assert.True(AutoStarter.TryReadShortcut(shortcutPath, out _, out var actualWorkingDir));
            Assert.Equal(AutoStarter.NormalizePath(Path.GetDirectoryName(appPath)), AutoStarter.NormalizePath(actualWorkingDir), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void EnsureShortcutRegistered_WhenShortcutMissing_CreatesShortcut()
        {
            var shortcutPath = Path.Combine(_tempRoot, "WGestures.lnk");
            var appPath = CreateDummyExe("Fresh", "WGestures.exe");

            Assert.False(File.Exists(shortcutPath));

            var updated = AutoStarter.EnsureShortcutRegistered(shortcutPath, appPath);

            Assert.True(updated);
            Assert.True(File.Exists(shortcutPath));
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, appPath));
        }

        [Fact]
        public void EnsureShortcutRegistered_WhenWriterFails_PreservesExistingShortcutAndThrows()
        {
            var shortcutPath = Path.Combine(_tempRoot, "PreserveOld.lnk");
            var oldExe = CreateDummyExe("OldStable", "WGestures.exe");
            var newExe = CreateDummyExe("NewBroken", "WGestures.exe");

            AutoStarter.CreateShortcut(shortcutPath, oldExe);
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, oldExe));

            Assert.Throws<IOException>(() =>
                AutoStarter.EnsureShortcutRegistered(shortcutPath, newExe, (_, __) => false));

            // Existing shortcut must still exist and point to oldExe untouched
            Assert.True(File.Exists(shortcutPath));
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, oldExe));
        }

        [Fact]
        public void NormalizePath_RejectsDriveRelativeAndRelativePaths_AcceptsSpecialChars()
        {
            Assert.Null(AutoStarter.NormalizePath(@"C:WGestures.exe"));
            Assert.Null(AutoStarter.NormalizePath(@"\WGestures.exe"));
            Assert.Null(AutoStarter.NormalizePath(@"relative\WGestures.exe"));

            var specialDir = Path.Combine(_tempRoot, "R&D's Apps");
            Directory.CreateDirectory(specialDir);
            var specialExe = Path.Combine(specialDir, "WGestures.exe");
            File.WriteAllBytes(specialExe, new byte[0]);

            var shortcutPath = Path.Combine(_tempRoot, "SpecialChars.lnk");
            Assert.True(AutoStarter.EnsureShortcutRegistered(shortcutPath, specialExe));
            Assert.True(AutoStarter.IsShortcutRegistered(shortcutPath, specialExe));
        }

        private string CreateDummyExe(string folderName, string fileName)
        {
            var dir = Path.Combine(_tempRoot, folderName);
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, fileName);
            File.WriteAllBytes(exePath, new byte[0]);
            return exePath;
        }

        private static void CreateRawShortcut(string shortcutPath, string targetPath, string workingDirectory)
        {
            object shellObj = null;
            object shortcutObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                Assert.NotNull(shellType);

                shellObj = Activator.CreateInstance(shellType);
                dynamic shell = shellObj;
                shortcutObj = shell.CreateShortcut(shortcutPath);
                dynamic shortcut = shortcutObj;

                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Save();
            }
            finally
            {
                if (shortcutObj != null && Marshal.IsComObject(shortcutObj)) Marshal.ReleaseComObject(shortcutObj);
                if (shellObj != null && Marshal.IsComObject(shellObj)) Marshal.ReleaseComObject(shellObj);
            }
        }
    }
}
