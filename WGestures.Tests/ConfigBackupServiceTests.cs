using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using WGestures.App;
using WGestures.App.Gui.Model;
using WGestures.Common.Config.Impl;
using WGestures.Core;
using WGestures.Core.Commands.Impl;
using WGestures.Core.Persistence.Impl;
using Xunit;

namespace WGestures.Tests
{
    public class ConfigBackupServiceTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _defaultConfigPath;
        private readonly string _defaultGesturesPath;

        public ConfigBackupServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "wg_cfg_backup_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            _defaultConfigPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "defaults", "config.plist");
            _defaultGesturesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "defaults", "gestures.wg2");

            Assert.True(File.Exists(_defaultConfigPath), "Expected defaults/config.plist: " + _defaultConfigPath);
            Assert.True(File.Exists(_defaultGesturesPath), "Expected defaults/gestures.wg2: " + _defaultGesturesPath);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // ignore cleanup errors in test teardown
            }
        }

        [Fact]
        public void BackupCorruptedFile_CreatesTimestampedBackupAndAvoidsSameSecondOverwrite()
        {
            var target = Path.Combine(_tempDir, "gestures.wg2");
            File.WriteAllText(target, "corrupted-v1", Encoding.UTF8);

            var ts = new DateTime(2026, 12, 29, 14, 30, 0);
            var firstBackup = ConfigBackupService.BackupCorruptedFile(target, ts);

            Assert.Equal(Path.Combine(_tempDir, "gestures.wg2.bak.20261229-143000"), firstBackup);
            Assert.True(File.Exists(firstBackup));
            Assert.Equal("corrupted-v1", File.ReadAllText(firstBackup, Encoding.UTF8));

            File.WriteAllText(target, "corrupted-v2", Encoding.UTF8);
            var secondBackup = ConfigBackupService.BackupCorruptedFile(target, ts);

            Assert.Equal(Path.Combine(_tempDir, "gestures.wg2.bak.20261229-143000.1"), secondBackup);
            Assert.True(File.Exists(secondBackup));
            Assert.Equal("corrupted-v1", File.ReadAllText(firstBackup, Encoding.UTF8));
            Assert.Equal("corrupted-v2", File.ReadAllText(secondBackup, Encoding.UTF8));
        }

        [Fact]
        public void LoadFailSafeConfigs_CorruptedFiles_BacksUpOriginalsBeforeFallback()
        {
            var configPath = Path.Combine(_tempDir, "config.plist");
            var gesturesPath = Path.Combine(_tempDir, "gestures.wg2");
            const string badPlist = "<plist><broken-xml";
            const string badJson = "{ not-valid-json }";

            File.WriteAllText(configPath, badPlist, Encoding.UTF8);
            File.WriteAllText(gesturesPath, badJson, Encoding.UTF8);

            var ts = new DateTime(2026, 12, 29, 14, 30, 0);
            var result = ConfigBackupService.LoadFailSafeConfigs(
                configPath,
                gesturesPath,
                _defaultConfigPath,
                _defaultGesturesPath,
                "1",
                "3",
                ts);

            Assert.True(result.HadRecovery);
            Assert.Equal(2, result.RecoveredFiles.Count);
            Assert.Equal("1", result.Config.FileVersion);
            Assert.Equal("3", result.IntentStore.FileVersion);
            Assert.NotNull(result.IntentStore.GlobalApp);

            var expectedConfigBak = Path.Combine(_tempDir, "config.plist.bak.20261229-143000");
            var expectedGesturesBak = Path.Combine(_tempDir, "gestures.wg2.bak.20261229-143000");

            Assert.True(File.Exists(expectedConfigBak));
            Assert.True(File.Exists(expectedGesturesBak));
            Assert.Equal(badPlist, File.ReadAllText(expectedConfigBak, Encoding.UTF8));
            Assert.Equal(badJson, File.ReadAllText(expectedGesturesBak, Encoding.UTF8));

            var message = ConfigBackupService.FormatRecoveryMessage(result);
            Assert.Contains(expectedConfigBak, message);
            Assert.Contains(expectedGesturesBak, message);
        }

        [Fact]
        public void LoadFailSafeConfigs_IncompatibleVersion_BacksUpOriginalAndFallsBack()
        {
            var configPath = Path.Combine(_tempDir, "config.plist");
            var gesturesPath = Path.Combine(_tempDir, "gestures.wg2");

            File.Copy(_defaultConfigPath, configPath, overwrite: true);
            File.Copy(_defaultGesturesPath, gesturesPath, overwrite: true);

            // Bump config.plist $$FileVersion to incompatible "99"
            var cfg = new PlistConfig(configPath);
            cfg.FileVersion = "99";
            cfg.Save();
            var oldConfigText = File.ReadAllText(configPath, Encoding.UTF8);

            var ts = new DateTime(2026, 12, 29, 15, 0, 5);
            var result = ConfigBackupService.LoadFailSafeConfigs(
                configPath,
                gesturesPath,
                _defaultConfigPath,
                _defaultGesturesPath,
                "1",
                "3",
                ts);

            Assert.True(result.HadRecovery);
            Assert.Single(result.RecoveredFiles);
            Assert.Equal("1", result.Config.FileVersion);

            var expectedBak = Path.Combine(_tempDir, "config.plist.bak.20261229-150005");
            Assert.True(File.Exists(expectedBak));
            Assert.Equal(oldConfigText, File.ReadAllText(expectedBak, Encoding.UTF8));
        }

        [Fact]
        public void LoadFailSafeConfigs_ValidFiles_LoadsWithoutRecoveryOrBackup()
        {
            var configPath = Path.Combine(_tempDir, "config.plist");
            var gesturesPath = Path.Combine(_tempDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, configPath, overwrite: true);
            File.Copy(_defaultGesturesPath, gesturesPath, overwrite: true);

            var result = ConfigBackupService.LoadFailSafeConfigs(
                configPath,
                gesturesPath,
                _defaultConfigPath,
                _defaultGesturesPath,
                "1",
                "3");

            Assert.False(result.HadRecovery);
            Assert.Empty(result.RecoveredFiles);
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }

        [Fact]
        public void ExportAndRestoreZipBackup_RoundtripPreservesFormatsAndAutoBacksUpPrevious()
        {
            var sourceDir = Path.Combine(_tempDir, "source");
            var liveDir = Path.Combine(_tempDir, "live");
            Directory.CreateDirectory(sourceDir);
            Directory.CreateDirectory(liveDir);

            var sourceConfigPath = Path.Combine(sourceDir, "config.plist");
            var sourceGesturesPath = Path.Combine(sourceDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, sourceConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, sourceGesturesPath, overwrite: true);

            // Customize source config & gestures so we can verify exact restoration
            var srcCfg = new PlistConfig(sourceConfigPath);
            srcCfg.Set("CustomTestMarker", "from-backup-zip");
            srcCfg.Save();

            var srcStore = new JsonGestureIntentStore(sourceGesturesPath, "3");
            var customApp = new OrderableExeApp
            {
                Name = "BackupTestApp",
                ExecutablePath = @"c:\tools\backuptest.exe",
                Order = 99
            };
            var gesture = new Gesture(GestureTriggerButton.Right);
            gesture.Add(Gesture.GestureDir.Up);
            gesture.Add(Gesture.GestureDir.Right);
            customApp.Add(new OrderableIntent
            {
                Name = "BackupTestIntent",
                Gesture = gesture,
                Command = new DoNothingCommand(),
                Order = 0
            });
            srcStore.Add(customApp);
            srcStore.Save();

            var zipPath = Path.Combine(_tempDir, "wgestures-backup.zip");
            ConfigBackupService.ExportZipBackup(sourceConfigPath, sourceGesturesPath, zipPath);

            Assert.True(File.Exists(zipPath));
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var names = archive.Entries.Select(e => e.FullName).OrderBy(n => n).ToArray();
                Assert.Equal(new[] { "config.plist", "gestures.wg2" }, names);
            }

            // Prepare distinct "live" files before restoring
            var liveConfigPath = Path.Combine(liveDir, "config.plist");
            var liveGesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var liveCfg = new PlistConfig(liveConfigPath);
            liveCfg.Set("CustomTestMarker", "before-restore");
            liveCfg.Save();
            var liveConfigBefore = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var liveGesturesBefore = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var restoreTs = new DateTime(2026, 12, 29, 16, 45, 10);
            var restoreResult = ConfigBackupService.RestoreFromZipBackup(
                zipPath,
                liveConfigPath,
                liveGesturesPath,
                "1",
                "3",
                restoreTs);

            // Verify auto-backups of previous live files exist with exact prior content
            Assert.Equal(Path.Combine(liveDir, "config.plist.bak.20261229-164510"), restoreResult.PreviousConfigBackupPath);
            Assert.Equal(Path.Combine(liveDir, "gestures.wg2.bak.20261229-164510"), restoreResult.PreviousGesturesBackupPath);
            Assert.Equal(liveConfigBefore, File.ReadAllText(restoreResult.PreviousConfigBackupPath, Encoding.UTF8));
            Assert.Equal(liveGesturesBefore, File.ReadAllText(restoreResult.PreviousGesturesBackupPath, Encoding.UTF8));

            // Verify restored v1 plist and v3 gestures ($type preserved)
            Assert.Equal("1", restoreResult.Config.FileVersion);
            Assert.Equal("from-backup-zip", restoreResult.Config.Get<string>("CustomTestMarker", null));
            Assert.Equal("3", restoreResult.IntentStore.FileVersion);
            Assert.True(restoreResult.IntentStore.TryGetExeApp(@"c:\tools\backuptest.exe", out var restoredApp));
            Assert.IsType<OrderableExeApp>(restoredApp);
            Assert.Equal("BackupTestApp", restoredApp.Name);
        }

        [Fact]
        public void RestoreFromZipBackup_CorruptedZip_RejectsAndLeavesLiveFilesUntouched()
        {
            var liveConfigPath = Path.Combine(_tempDir, "live_corrupt_zip_config.plist");
            var liveGesturesPath = Path.Combine(_tempDir, "live_corrupt_zip_gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var origConfig = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var origGestures = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var badZip = Path.Combine(_tempDir, "not-a-zip.zip");
            File.WriteAllText(badZip, "this is definitely not a zip archive", Encoding.UTF8);

            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badZip, liveConfigPath, liveGesturesPath, "1", "3"));

            Assert.Equal(origConfig, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(origGestures, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }

        [Fact]
        public void RestoreFromZipBackup_MissingRequiredEntry_RejectsAndLeavesLiveFilesUntouched()
        {
            var liveConfigPath = Path.Combine(_tempDir, "live_missing_config.plist");
            var liveGesturesPath = Path.Combine(_tempDir, "live_missing_gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var origConfig = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var origGestures = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var incompleteZip = Path.Combine(_tempDir, "missing-gestures.zip");
            using (var fs = new FileStream(incompleteZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(_defaultConfigPath, "config.plist");
            }

            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.RestoreFromZipBackup(incompleteZip, liveConfigPath, liveGesturesPath, "1", "3"));

            Assert.Equal(origConfig, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(origGestures, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }

        [Fact]
        public void RestoreFromZipBackup_CorruptedContentInsideZip_RejectsAndLeavesLiveFilesUntouched()
        {
            var liveConfigPath = Path.Combine(_tempDir, "live_bad_inner_config.plist");
            var liveGesturesPath = Path.Combine(_tempDir, "live_bad_inner_gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var origConfig = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var origGestures = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var badInnerGestures = Path.Combine(_tempDir, "bad_inner.wg2");
            File.WriteAllText(badInnerGestures, "{ broken json", Encoding.UTF8);

            var badContentZip = Path.Combine(_tempDir, "bad-content.zip");
            using (var fs = new FileStream(badContentZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(_defaultConfigPath, "config.plist");
                archive.CreateEntryFromFile(badInnerGestures, "gestures.wg2");
            }

            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badContentZip, liveConfigPath, liveGesturesPath, "1", "3"));

            Assert.Equal(origConfig, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(origGestures, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }

        [Fact]
        public void RestoreFromZipBackup_IncompatibleConfigVersionInZip_RejectsAndLeavesLiveFilesUntouched()
        {
            var liveConfigPath = Path.Combine(_tempDir, "live_ver_config.plist");
            var liveGesturesPath = Path.Combine(_tempDir, "live_ver_gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var origConfig = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var origGestures = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var incompatibleConfig = Path.Combine(_tempDir, "incompat_config.plist");
            File.Copy(_defaultConfigPath, incompatibleConfig, overwrite: true);
            var cfg = new PlistConfig(incompatibleConfig);
            cfg.FileVersion = "99";
            cfg.Save();

            var badVersionZip = Path.Combine(_tempDir, "bad-version.zip");
            using (var fs = new FileStream(badVersionZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(incompatibleConfig, "config.plist");
                archive.CreateEntryFromFile(_defaultGesturesPath, "gestures.wg2");
            }

            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badVersionZip, liveConfigPath, liveGesturesPath, "1", "3"));

            Assert.Equal(origConfig, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(origGestures, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }
    }
}
