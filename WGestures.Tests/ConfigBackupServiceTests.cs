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

            var ex = Assert.Throws<ZipRestoreException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badZip, liveConfigPath, liveGesturesPath, "1", "3"));
            Assert.False(ex.DiskModified);
            Assert.IsType<InvalidDataException>(ex.InnerException);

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

            var ex = Assert.Throws<ZipRestoreException>(() =>
                ConfigBackupService.RestoreFromZipBackup(incompleteZip, liveConfigPath, liveGesturesPath, "1", "3"));
            Assert.False(ex.DiskModified);
            Assert.IsType<InvalidDataException>(ex.InnerException);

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

            var ex = Assert.Throws<ZipRestoreException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badContentZip, liveConfigPath, liveGesturesPath, "1", "3"));
            Assert.False(ex.DiskModified);
            Assert.IsType<InvalidDataException>(ex.InnerException);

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

            var ex = Assert.Throws<ZipRestoreException>(() =>
                ConfigBackupService.RestoreFromZipBackup(badVersionZip, liveConfigPath, liveGesturesPath, "1", "3"));
            Assert.False(ex.DiskModified);
            Assert.IsType<InvalidDataException>(ex.InnerException);

            Assert.Equal(origConfig, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(origGestures, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(_tempDir, "*.bak.*"));
        }

        [Fact]
        public void ValidateZipBackup_RejectsCrossDirectoryPairDuplicateEntriesAndOversizedEntry()
        {
            var crossDirZip = Path.Combine(_tempDir, "cross-dir.zip");
            using (var fs = new FileStream(crossDirZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(_defaultConfigPath, "dirA/config.plist");
                archive.CreateEntryFromFile(_defaultGesturesPath, "dirB/gestures.wg2");
            }
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateZipBackup(crossDirZip, "1", "3"));

            var duplicateZip = Path.Combine(_tempDir, "dup.zip");
            using (var fs = new FileStream(duplicateZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(_defaultConfigPath, "config.plist");
                archive.CreateEntryFromFile(_defaultConfigPath, "sub/config.plist");
                archive.CreateEntryFromFile(_defaultGesturesPath, "gestures.wg2");
            }
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateZipBackup(duplicateZip, "1", "3"));

            var normalZip = Path.Combine(_tempDir, "size-limit.zip");
            using (var fs = new FileStream(normalZip, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(_defaultConfigPath, "config.plist");
                archive.CreateEntryFromFile(_defaultGesturesPath, "gestures.wg2");
            }
            // Enforce tiny limit (100 bytes) to verify streaming byte cap
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateZipBackup(normalZip, "1", "3", maxEntryBytes: 100));
        }

        [Fact]
        public void ValidateAndLoadGestures_RejectsDisallowedTypeInJson()
        {
            var maliciousPath = Path.Combine(_tempDir, "malicious.wg2");
            var payload = "{\"FileVersion\":\"3\",\"Global\":{\"$type\":\"System.Diagnostics.Process, System\"},\"Apps\":{},\"HotCornerCommands\":[]}";
            File.WriteAllText(maliciousPath, payload, Encoding.UTF8);

            Assert.ThrowsAny<Exception>(() =>
                ConfigBackupService.ValidateAndLoadGestures(maliciousPath, "3"));
        }

        [Fact]
        public void ValidateAndLoadConfig_RejectsMissingAutoStartWrongTypeAndOutOfRangeValues()
        {
            var missingKeyPath = Path.Combine(_tempDir, "missing_autostart.plist");
            var plistText = File.ReadAllText(_defaultConfigPath, Encoding.UTF8)
                .Replace("<key>AutoStart</key>\r\n    <true />", "")
                .Replace("<key>AutoStart</key>\n    <true />", "");
            File.WriteAllText(missingKeyPath, plistText, Encoding.UTF8);
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateAndLoadConfig(missingKeyPath, "1"));

            var badTypePath = Path.Combine(_tempDir, "bad_type.plist");
            File.Copy(_defaultConfigPath, badTypePath, overwrite: true);
            var cfgBadType = new PlistConfig(badTypePath);
            cfgBadType.Set(ConfigKeys.AutoStart, "not-a-bool");
            cfgBadType.Save();
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateAndLoadConfig(badTypePath, "1"));

            var badRangePath = Path.Combine(_tempDir, "bad_range.plist");
            File.Copy(_defaultConfigPath, badRangePath, overwrite: true);
            var cfgBadRange = new PlistConfig(badRangePath);
            cfgBadRange.Set(ConfigKeys.PathTrackerInitialValidMove, 99999);
            cfgBadRange.Save();
            Assert.Throws<InvalidDataException>(() =>
                ConfigBackupService.ValidateAndLoadConfig(badRangePath, "1"));
        }

        [Fact]
        public void LoadFailSafeConfigs_LockedFile_ThrowsConfigAccessExceptionAndPreservesOriginal()
        {
            var liveDir = Path.Combine(_tempDir, "locked_load");
            Directory.CreateDirectory(liveDir);
            var configPath = Path.Combine(liveDir, "config.plist");
            var gesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, configPath, overwrite: true);
            File.Copy(_defaultGesturesPath, gesturesPath, overwrite: true);
            var originalContent = File.ReadAllText(configPath, Encoding.UTF8);

            using (var lockStream = new FileStream(configPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<ConfigAccessException>(() =>
                    ConfigBackupService.LoadFailSafeConfigs(
                        configPath,
                        gesturesPath,
                        _defaultConfigPath,
                        _defaultGesturesPath,
                        "1",
                        "3"));
            }

            Assert.Equal(originalContent, File.ReadAllText(configPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(liveDir, "*.bak.*"));
        }

        [Fact]
        public void ExportZipBackup_RejectsTargetInsideActiveConfigDirectory()
        {
            var activeDir = Path.Combine(_tempDir, "active_export");
            Directory.CreateDirectory(activeDir);
            var configPath = Path.Combine(activeDir, "config.plist");
            var gesturesPath = Path.Combine(activeDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, configPath, overwrite: true);
            File.Copy(_defaultGesturesPath, gesturesPath, overwrite: true);

            var insideZip = Path.Combine(activeDir, "backup.zip");
            Assert.Throws<InvalidOperationException>(() =>
                ConfigBackupService.ExportZipBackup(configPath, gesturesPath, insideZip));
        }

        [Fact]
        public void RestoreFromZipBackup_WhenSecondTargetLocked_RollsBackFirstFileAndReportsBackups()
        {
            var srcDir = Path.Combine(_tempDir, "tx_src");
            var liveDir = Path.Combine(_tempDir, "tx_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var srcCfg = new PlistConfig(srcConfig);
            srcCfg.Set("TxMarker", "new-from-zip");
            srcCfg.Save();

            var zipPath = Path.Combine(_tempDir, "tx-backup.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            var liveConfig = Path.Combine(liveDir, "config.plist");
            var liveGestures = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGestures, overwrite: true);
            var liveCfg = new PlistConfig(liveConfig);
            liveCfg.Set("TxMarker", "original-live");
            liveCfg.Save();

            var originalLiveConfigText = File.ReadAllText(liveConfig, Encoding.UTF8);
            var originalLiveGesturesText = File.ReadAllText(liveGestures, Encoding.UTF8);

            // Lock second target (gestures.wg2) for read-only (allows BackupCorruptedFile to read, blocks File.Replace)
            using (var lockStream = new FileStream(liveGestures, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var ex = Assert.Throws<ZipRestoreException>(() =>
                    ConfigBackupService.RestoreFromZipBackup(zipPath, liveConfig, liveGestures, "1", "3"));

                Assert.Equal("replace", ex.Phase);
                Assert.True(ex.DiskModified);
                Assert.True(ex.RollbackAttempted);
                Assert.True(ex.RollbackSucceeded);
                Assert.False(string.IsNullOrEmpty(ex.PreviousConfigBackupPath));
                Assert.False(string.IsNullOrEmpty(ex.PreviousGesturesBackupPath));
            }

            // First target (config.plist) must be rolled back to its exact original content
            Assert.Equal(originalLiveConfigText, File.ReadAllText(liveConfig, Encoding.UTF8));
            Assert.Equal(originalLiveGesturesText, File.ReadAllText(liveGestures, Encoding.UTF8));
        }

        [Fact]
        public void AbstractDictConfig_ReplaceWith_RemovesStaleKeysInsteadOfMerging()
        {
            var cfgPath1 = Path.Combine(_tempDir, "replace_1.plist");
            var cfgPath2 = Path.Combine(_tempDir, "replace_2.plist");
            File.Copy(_defaultConfigPath, cfgPath1, overwrite: true);
            File.Copy(_defaultConfigPath, cfgPath2, overwrite: true);

            var live = new PlistConfig(cfgPath1);
            live.Set("StaleLocalOnlyKey", "should-disappear");

            var incoming = new PlistConfig(cfgPath2);
            incoming.Set("IncomingKey", "from-backup");

            live.ReplaceWith(incoming);

            Assert.False(live.IsSet("StaleLocalOnlyKey"));
            Assert.Equal("from-backup", live.Get<string>("IncomingKey", null));
        }

        [Fact]
        public void LoadFailSafeAndZipRoundTrip_AcceptsValidUiBoundaryValues_WithoutRecovery()
        {
            var srcDir = Path.Combine(_tempDir, "boundary_src");
            var liveDir = Path.Combine(_tempDir, "boundary_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);

            // Set all 3 UI-valid boundary values: InitialStayTimeout=20ms, InitialValidMove=0, TriggerButton=0
            var cfg = new PlistConfig(srcConfig);
            cfg.Set(ConfigKeys.PathTrackerInitialStayTimoutMillis, 20);
            cfg.Set(ConfigKeys.PathTrackerInitialValidMove, 0);
            cfg.Set(ConfigKeys.PathTrackerTriggerButton, 0);
            cfg.Save();

            // Simulate restart reload
            var loaded = ConfigBackupService.LoadFailSafeConfigs(
                srcConfig,
                srcGestures,
                _defaultConfigPath,
                _defaultGesturesPath,
                "1",
                "3");
            Assert.False(loaded.HadRecovery);
            Assert.Equal(20, loaded.Config.Get<int>(ConfigKeys.PathTrackerInitialStayTimoutMillis));
            Assert.Equal(0, loaded.Config.Get<int>(ConfigKeys.PathTrackerInitialValidMove));
            Assert.Equal(0, loaded.Config.Get<int>(ConfigKeys.PathTrackerTriggerButton));

            // ZIP export -> restore -> reload round-trip
            var zipPath = Path.Combine(_tempDir, "boundary.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            var liveConfig = Path.Combine(liveDir, "config.plist");
            var liveGestures = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGestures, overwrite: true);

            var restored = ConfigBackupService.RestoreFromZipBackup(zipPath, liveConfig, liveGestures, "1", "3");
            Assert.Equal(20, restored.Config.Get<int>(ConfigKeys.PathTrackerInitialStayTimoutMillis));
            Assert.Equal(0, restored.Config.Get<int>(ConfigKeys.PathTrackerInitialValidMove));
            Assert.Equal(0, restored.Config.Get<int>(ConfigKeys.PathTrackerTriggerButton));

            var reloadedAfterRestore = ConfigBackupService.LoadFailSafeConfigs(
                liveConfig,
                liveGestures,
                _defaultConfigPath,
                _defaultGesturesPath,
                "1",
                "3");
            Assert.False(reloadedAfterRestore.HadRecovery);
            Assert.Equal(20, reloadedAfterRestore.Config.Get<int>(ConfigKeys.PathTrackerInitialStayTimoutMillis));
            Assert.Equal(0, reloadedAfterRestore.Config.Get<int>(ConfigKeys.PathTrackerInitialValidMove));
            Assert.Equal(0, reloadedAfterRestore.Config.Get<int>(ConfigKeys.PathTrackerTriggerButton));
        }

        [Fact]
        public void RestoreFromZipBackup_WhenFirstTargetDidNotExistAndSecondLocked_CleansUpCreatedFirstFile()
        {
            var srcDir = Path.Combine(_tempDir, "first_missing_src");
            var liveDir = Path.Combine(_tempDir, "first_missing_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);

            var zipPath = Path.Combine(_tempDir, "first-missing.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            // First target (config.plist) intentionally does NOT exist; second target (gestures.wg2) exists and is locked
            var liveConfig = Path.Combine(liveDir, "config.plist");
            var liveGestures = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultGesturesPath, liveGestures, overwrite: true);
            Assert.False(File.Exists(liveConfig));

            using (var lockStream = new FileStream(liveGestures, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var ex = Assert.Throws<ZipRestoreException>(() =>
                    ConfigBackupService.RestoreFromZipBackup(zipPath, liveConfig, liveGestures, "1", "3"));

                Assert.Equal("replace", ex.Phase);
                Assert.True(ex.DiskModified);
                Assert.True(ex.RollbackAttempted);
                Assert.True(ex.RollbackSucceeded);
            }

            // Newly created config.plist must be cleaned up on rollback
            Assert.False(File.Exists(liveConfig));

            // Also verify TryRollbackFiles reports failure when an originally existing file has no backup available
            string rollbackErr;
            var ok = ConfigBackupService.TryRollbackFiles(
                liveGestures,
                configOriginallyExisted: true,
                prevConfigBackupPath: Path.Combine(liveDir, "nonexistent.bak"),
                targetGesturesPath: null,
                gesturesOriginallyExisted: false,
                prevGesturesBackupPath: null,
                out rollbackErr);
            Assert.False(ok);
            Assert.False(string.IsNullOrEmpty(rollbackErr));
        }

        [Fact]
        public void RestoreAndApplyTransaction_WhenPostImportSaveFails_RollsBackDiskConfigAndInMemoryGestures()
        {
            var srcDir = Path.Combine(_tempDir, "apply_src");
            var liveDir = Path.Combine(_tempDir, "apply_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            // Prepare incoming backup with an "IncomingApp"
            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var srcCfg = new PlistConfig(srcConfig);
            srcCfg.Set("ApplyMarker", "incoming");
            srcCfg.Save();
            var srcStore = new JsonGestureIntentStore(srcGestures, "3");
            srcStore.Add(new OrderableExeApp { Name = "IncomingApp", ExecutablePath = @"c:\incoming\app.exe", Order = 10 });
            srcStore.Save();

            var zipPath = Path.Combine(_tempDir, "apply-fail.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            // Prepare live state with "OriginalApp"
            var liveConfigPath = Path.Combine(liveDir, "config.plist");
            var liveGesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);
            var liveCfg = new PlistConfig(liveConfigPath);
            liveCfg.Set("ApplyMarker", "original");
            liveCfg.Save();
            var liveStore = new JsonGestureIntentStore(liveGesturesPath, "3");
            liveStore.Add(new OrderableExeApp { Name = "OriginalApp", ExecutablePath = @"c:\original\app.exe", Order = 5 });
            liveStore.Save();

            // Inject failure AFTER liveStore.Import has mutated in-memory gestures
            var ex = Assert.Throws<ZipRestoreException>(() =>
                WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                    zipPath,
                    liveConfigPath,
                    liveGesturesPath,
                    "1",
                    "3",
                    liveCfg,
                    liveStore,
                    reApplyConfig: () => { },
                    saveConfig: () => liveCfg.Save(),
                    saveIntentStore: () => { throw new IOException("simulated post-import save failure"); },
                    onIntentStoreChanged: () => { }));

            Assert.Equal("apply", ex.Phase);
            Assert.True(ex.RollbackAttempted);
            Assert.True(ex.RollbackSucceeded);

            // Verify in-memory config & gestures rolled back cleanly
            Assert.Equal("original", liveCfg.Get<string>("ApplyMarker", null));
            Assert.True(liveStore.TryGetExeApp(@"c:\original\app.exe", out _));
            Assert.False(liveStore.TryGetExeApp(@"c:\incoming\app.exe", out _));

            // Simulate closing settings (saving liveStore) and reloading from disk: original gestures must remain intact
            liveCfg.Save();
            liveStore.Save();

            var reloadedCfg = new PlistConfig(liveConfigPath);
            var reloadedStore = new JsonGestureIntentStore(liveGesturesPath, "3");
            Assert.Equal("original", reloadedCfg.Get<string>("ApplyMarker", null));
            Assert.True(reloadedStore.TryGetExeApp(@"c:\original\app.exe", out _));
            Assert.False(reloadedStore.TryGetExeApp(@"c:\incoming\app.exe", out _));

            // Re-fetching live app from rolled-back store (as UI RefreshAllControlsAfterRestore does),
            // continuing to edit, saving, and reloading from disk must persist cleanly.
            Assert.True(liveStore.TryGetExeApp(@"c:\original\app.exe", out var reboundApp));
            reboundApp.Name = "EditedAfterRollback";
            liveStore.Save();

            var afterEditStore = new JsonGestureIntentStore(liveGesturesPath, "3");
            Assert.True(afterEditStore.TryGetExeApp(@"c:\original\app.exe", out var persistedApp));
            Assert.Equal("EditedAfterRollback", persistedApp.Name);
        }

        [Fact]
        public void ApplyPauseResumeHotKey_WhenNewHotKeyConflicts_TriggersTransactionRollbackAndRestoresOriginalHotKey()
        {
            var srcDir = Path.Combine(_tempDir, "hk_src");
            var liveDir = Path.Combine(_tempDir, "hk_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            var origHotKey = new WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey(
                WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.ModifierKeys.Control |
                WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.ModifierKeys.Alt,
                System.Windows.Forms.Keys.W);
            var conflictingHotKey = new WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey(
                WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.ModifierKeys.Control |
                WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.ModifierKeys.Shift,
                System.Windows.Forms.Keys.P);

            // Incoming ZIP uses conflictingHotKey
            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var srcCfg = new PlistConfig(srcConfig);
            srcCfg.Set(ConfigKeys.PauseResumeHotKey, conflictingHotKey.ToBytes());
            srcCfg.Save();

            var zipPath = Path.Combine(_tempDir, "hk-conflict.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            // Live config uses origHotKey
            var liveConfigPath = Path.Combine(liveDir, "config.plist");
            var liveGesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);
            var liveCfg = new PlistConfig(liveConfigPath);
            liveCfg.Set(ConfigKeys.PauseResumeHotKey, origHotKey.ToBytes());
            liveCfg.Save();
            var liveStore = new JsonGestureIntentStore(liveGesturesPath, "3");

            WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey? registered = origHotKey;
            var ex = Assert.Throws<ZipRestoreException>(() =>
                WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                    zipPath,
                    liveConfigPath,
                    liveGesturesPath,
                    "1",
                    "3",
                    liveCfg,
                    liveStore,
                    reApplyConfig: () =>
                    {
                        var bytes = liveCfg.Get<byte[]>(ConfigKeys.PauseResumeHotKey, null);
                        WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey? target =
                            (bytes != null && bytes.Length == 8)
                                ? (WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey?)
                                    WGestures.Common.OsSpecific.Windows.GlobalHotKeyManager.HotKey.FromBytes(bytes)
                                : null;
                        WGestures.App.Gui.Windows.SettingsFormController.ApplyPauseResumeHotKey(
                            target,
                            registered,
                            hk =>
                            {
                                // Simulate GlobalHotKeyManager unregistering old key before trying new key
                                registered = null;
                                if (hk.Equals(conflictingHotKey)) return false;
                                registered = hk;
                                return true;
                            },
                            () => { registered = null; },
                            b => liveCfg.Set(ConfigKeys.PauseResumeHotKey, b),
                            throwOnConflict: true);
                    },
                    saveConfig: () => liveCfg.Save(),
                    saveIntentStore: () => liveStore.Save(),
                    onIntentStoreChanged: () => { }));

            Assert.Equal("apply", ex.Phase);
            Assert.True(ex.RollbackAttempted);
            Assert.True(ex.RollbackSucceeded);
            Assert.Equal(origHotKey, registered);

            var reloadedCfg = new PlistConfig(liveConfigPath);
            Assert.Equal(origHotKey.ToBytes(), reloadedCfg.Get<byte[]>(ConfigKeys.PauseResumeHotKey));
        }

        [Fact]
        public void RestoreAndApplyTransaction_Success_PreservesUnsavedInMemoryEditsInBackup()
        {
            var srcDir = Path.Combine(_tempDir, "unsaved_src");
            var liveDir = Path.Combine(_tempDir, "unsaved_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            // Prepare incoming backup ZIP
            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var srcCfg = new PlistConfig(srcConfig);
            srcCfg.Set("RestoreSourceMarker", "from-zip");
            srcCfg.Save();

            var zipPath = Path.Combine(_tempDir, "unsaved-restore.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            // Prepare live files on disk with app named "cmd"
            var liveConfigPath = Path.Combine(liveDir, "config.plist");
            var liveGesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);

            var liveCfg = new PlistConfig(liveConfigPath);
            var liveStore = new JsonGestureIntentStore(liveGesturesPath, "3");
            Assert.True(liveStore.TryGetExeApp(@"c:\windows\system32\cmd.exe", out var cmdApp));

            // Make UNSAVED in-memory edits (do NOT save to disk!)
            cmdApp.Name = "UnsavedEdit";
            liveCfg.Set("UnsavedConfigMarker", "in-memory-only");

            var result = WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                zipPath,
                liveConfigPath,
                liveGesturesPath,
                "1",
                "3",
                liveCfg,
                liveStore,
                reApplyConfig: () => { },
                saveConfig: () => liveCfg.Save(),
                saveIntentStore: () => liveStore.Save(),
                onIntentStoreChanged: () => { });

            // Active state has restored ZIP contents
            Assert.Equal("from-zip", liveCfg.Get<string>("RestoreSourceMarker", null));
            Assert.False(liveCfg.IsSet("UnsavedConfigMarker"));

            // User-facing backups MUST preserve the unsaved in-memory edits!
            Assert.True(File.Exists(result.PreviousGesturesBackupPath));
            var backupStore = new JsonGestureIntentStore(result.PreviousGesturesBackupPath, "3");
            Assert.True(backupStore.TryGetExeApp(@"c:\windows\system32\cmd.exe", out var backedUpApp));
            Assert.Equal("UnsavedEdit", backedUpApp.Name);

            Assert.True(File.Exists(result.PreviousConfigBackupPath));
            var backupCfg = new PlistConfig(result.PreviousConfigBackupPath);
            Assert.Equal("in-memory-only", backupCfg.Get<string>("UnsavedConfigMarker", null));
        }

        [Fact]
        public void RestoreAndApplyTransaction_WhenSecondInMemorySnapshotFails_AbortsWithoutModifyingDiskOrMemory()
        {
            var srcDir = Path.Combine(_tempDir, "snap2_src");
            var liveDir = Path.Combine(_tempDir, "snap2_live");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDir);

            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var srcCfg = new PlistConfig(srcConfig);
            srcCfg.Set("RestoreSourceMarker", "from-zip");
            srcCfg.Save();

            var zipPath = Path.Combine(_tempDir, "snap2-fail.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            var liveConfigPath = Path.Combine(liveDir, "config.plist");
            var liveGesturesPath = Path.Combine(liveDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, liveConfigPath, overwrite: true);
            File.Copy(_defaultGesturesPath, liveGesturesPath, overwrite: true);
            var diskConfigBefore = File.ReadAllText(liveConfigPath, Encoding.UTF8);
            var diskGesturesBefore = File.ReadAllText(liveGesturesPath, Encoding.UTF8);

            var liveCfg = new PlistConfig(liveConfigPath);
            var liveStore = new JsonGestureIntentStore(liveGesturesPath, "3");
            Assert.True(liveStore.TryGetExeApp(@"c:\windows\system32\cmd.exe", out var cmdApp));

            // Unsaved in-memory edits
            cmdApp.Name = "UnsavedEdit";
            liveCfg.Set("UnsavedConfigMarker", "must-survive");

            var writeCount = 0;
            var ex = Assert.Throws<ZipRestoreException>(() =>
                WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                    zipPath,
                    liveConfigPath,
                    liveGesturesPath,
                    "1",
                    "3",
                    liveCfg,
                    liveStore,
                    reApplyConfig: () => { },
                    saveConfig: () => liveCfg.Save(),
                    saveIntentStore: () => liveStore.Save(),
                    onIntentStoreChanged: () => { },
                    inMemoryBackupWriter: (path, cfg, store, ts) =>
                    {
                        writeCount++;
                        if (writeCount == 2)
                        {
                            throw new IOException("simulated lock on second in-memory snapshot");
                        }
                        return ConfigBackupService.CreateInMemoryBackupFile(path, cfg, store, ts);
                    }));

            Assert.Equal("backup", ex.Phase);
            Assert.False(ex.DiskModified);

            // Active disk files and in-memory edits must both be completely intact, and first partial backup cleaned up
            Assert.Equal(diskConfigBefore, File.ReadAllText(liveConfigPath, Encoding.UTF8));
            Assert.Equal(diskGesturesBefore, File.ReadAllText(liveGesturesPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(liveDir, "*.bak.*"));
            Assert.Equal("UnsavedEdit", cmdApp.Name);
            Assert.Equal("must-survive", liveCfg.Get<string>("UnsavedConfigMarker", null));
            Assert.False(liveCfg.IsSet("RestoreSourceMarker"));
        }

        [Fact]
        public void RestoreAndApplyTransaction_WhenOriginalDiskFilesMissing_WritesInMemoryBackupsAndHandlesRestoreAndRollback()
        {
            var srcDir = Path.Combine(_tempDir, "missing_disk_src");
            var liveDirOk = Path.Combine(_tempDir, "missing_disk_live_ok");
            var liveDirFail = Path.Combine(_tempDir, "missing_disk_live_fail");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(liveDirOk);
            Directory.CreateDirectory(liveDirFail);

            var srcConfig = Path.Combine(srcDir, "config.plist");
            var srcGestures = Path.Combine(srcDir, "gestures.wg2");
            File.Copy(_defaultConfigPath, srcConfig, overwrite: true);
            File.Copy(_defaultGesturesPath, srcGestures, overwrite: true);
            var zipPath = Path.Combine(_tempDir, "missing-disk.zip");
            ConfigBackupService.ExportZipBackup(srcConfig, srcGestures, zipPath);

            // Subcase A: Original disk files do not exist; restore succeeds and user backups preserve in-memory state
            var liveConfigOk = Path.Combine(liveDirOk, "config.plist");
            var liveGesturesOk = Path.Combine(liveDirOk, "gestures.wg2");
            var liveCfgOk = new PlistConfig { PlistPath = liveConfigOk, FileVersion = "1" };
            liveCfgOk.Set(ConfigKeys.AutoStart, true);
            liveCfgOk.Set("MissingDiskMarker", "mem-only");
            var liveStoreOk = new JsonGestureIntentStore(liveGesturesOk, "3");
            liveStoreOk.Add(new OrderableExeApp { Name = "UnsavedWhenMissing", ExecutablePath = @"c:\missing\app.exe", Order = 1 });
            Assert.False(File.Exists(liveConfigOk));
            Assert.False(File.Exists(liveGesturesOk));

            var okResult = WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                zipPath,
                liveConfigOk,
                liveGesturesOk,
                "1",
                "3",
                liveCfgOk,
                liveStoreOk,
                reApplyConfig: () => { },
                saveConfig: () => liveCfgOk.Save(),
                saveIntentStore: () => liveStoreOk.Save(),
                onIntentStoreChanged: () => { });

            Assert.True(File.Exists(liveConfigOk));
            Assert.True(File.Exists(liveGesturesOk));
            Assert.True(File.Exists(okResult.PreviousConfigBackupPath));
            Assert.True(File.Exists(okResult.PreviousGesturesBackupPath));
            var backedUpStore = new JsonGestureIntentStore(okResult.PreviousGesturesBackupPath, "3");
            Assert.True(backedUpStore.TryGetExeApp(@"c:\missing\app.exe", out var backedUpMissingApp));
            Assert.Equal("UnsavedWhenMissing", backedUpMissingApp.Name);

            // Subcase B: Original disk files do not exist; apply fails -> newly created disk files deleted & memory restored
            var liveConfigFail = Path.Combine(liveDirFail, "config.plist");
            var liveGesturesFail = Path.Combine(liveDirFail, "gestures.wg2");
            var liveCfgFail = new PlistConfig { PlistPath = liveConfigFail, FileVersion = "1" };
            liveCfgFail.Set(ConfigKeys.AutoStart, true);
            liveCfgFail.Set("MissingDiskMarker", "mem-only-fail");
            var liveStoreFail = new JsonGestureIntentStore(liveGesturesFail, "3");
            liveStoreFail.Add(new OrderableExeApp { Name = "UnsavedWhenMissing", ExecutablePath = @"c:\missing\app.exe", Order = 1 });

            var failEx = Assert.Throws<ZipRestoreException>(() =>
                WGestures.App.Gui.Windows.SettingsFormController.RestoreAndApplyTransaction(
                    zipPath,
                    liveConfigFail,
                    liveGesturesFail,
                    "1",
                    "3",
                    liveCfgFail,
                    liveStoreFail,
                    reApplyConfig: () => { },
                    saveConfig: () => liveCfgFail.Save(),
                    saveIntentStore: () => { throw new IOException("simulated save failure"); },
                    onIntentStoreChanged: () => { }));

            Assert.Equal("apply", failEx.Phase);
            Assert.True(failEx.RollbackAttempted);
            Assert.True(failEx.RollbackSucceeded);
            Assert.False(File.Exists(liveConfigFail));
            Assert.False(File.Exists(liveGesturesFail));
            Assert.True(liveStoreFail.TryGetExeApp(@"c:\missing\app.exe", out var rolledBackApp));
            Assert.Equal("UnsavedWhenMissing", rolledBackApp.Name);
        }
    }
}
