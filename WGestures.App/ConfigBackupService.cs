using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using WGestures.Common.Config.Impl;
using WGestures.Core.Persistence.Impl;

namespace WGestures.App
{
    internal sealed class ConfigRecoveryRecord
    {
        public string OriginalPath { get; }
        public string BackupPath { get; }
        public string Reason { get; }

        public ConfigRecoveryRecord(string originalPath, string backupPath, string reason)
        {
            OriginalPath = originalPath;
            BackupPath = backupPath;
            Reason = reason;
        }
    }

    internal sealed class FailSafeLoadResult
    {
        public PlistConfig Config { get; }
        public JsonGestureIntentStore IntentStore { get; }
        public IReadOnlyList<ConfigRecoveryRecord> RecoveredFiles { get; }
        public bool HadRecovery => RecoveredFiles.Count > 0;

        public FailSafeLoadResult(
            PlistConfig config,
            JsonGestureIntentStore intentStore,
            IReadOnlyList<ConfigRecoveryRecord> recoveredFiles)
        {
            Config = config;
            IntentStore = intentStore;
            RecoveredFiles = recoveredFiles ?? new List<ConfigRecoveryRecord>();
        }
    }

    internal sealed class ZipRestoreResult
    {
        public PlistConfig Config { get; }
        public JsonGestureIntentStore IntentStore { get; }
        public string PreviousConfigBackupPath { get; }
        public string PreviousGesturesBackupPath { get; }

        public ZipRestoreResult(
            PlistConfig config,
            JsonGestureIntentStore intentStore,
            string previousConfigBackupPath,
            string previousGesturesBackupPath)
        {
            Config = config;
            IntentStore = intentStore;
            PreviousConfigBackupPath = previousConfigBackupPath;
            PreviousGesturesBackupPath = previousGesturesBackupPath;
        }
    }

    /// <summary>
    /// 负责配置文件损坏前安全归档备份，以及 user-data 的标准 ZIP 导出与校验恢复。
    /// </summary>
    internal static class ConfigBackupService
    {
        public const string ConfigFileName = "config.plist";
        public const string GesturesFileName = "gestures.wg2";
        public const string BackupTimestampFormat = "yyyyMMdd-HHmmss";

        /// <summary>
        /// 将指定文件安全归档备份为 &lt;原文件名&gt;.bak.&lt;yyyyMMdd-HHmmss&gt;，不会覆盖已有备份。
        /// </summary>
        public static string BackupCorruptedFile(string filePath, DateTime? timestamp = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            var directory = Path.GetDirectoryName(filePath);
            var fileName = Path.GetFileName(filePath);
            var stamp = (timestamp ?? DateTime.Now).ToString(BackupTimestampFormat, CultureInfo.InvariantCulture);
            var baseBackupPath = Path.Combine(directory ?? string.Empty, fileName + ".bak." + stamp);

            var backupPath = baseBackupPath;
            var suffix = 1;
            while (File.Exists(backupPath))
            {
                backupPath = baseBackupPath + "." + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }

            File.Copy(filePath, backupPath, overwrite: false);
            return backupPath;
        }

        /// <summary>
        /// 安全加载 config.plist 与 gestures.wg2。
        /// 若文件缺失则复制默认文件；若解析异常或版本不兼容，先归档备份原件再写入默认文件。
        /// </summary>
        public static FailSafeLoadResult LoadFailSafeConfigs(
            string configPath,
            string gesturesPath,
            string defaultConfigPath,
            string defaultGesturesPath,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            DateTime? timestamp = null)
        {
            EnsureParentDirectory(configPath);
            EnsureParentDirectory(gesturesPath);

            var now = timestamp ?? DateTime.Now;
            var recovered = new List<ConfigRecoveryRecord>();

            if (!File.Exists(configPath))
            {
                File.Copy(defaultConfigPath, configPath, overwrite: true);
            }

            if (!File.Exists(gesturesPath))
            {
                File.Copy(defaultGesturesPath, gesturesPath, overwrite: true);
            }

            PlistConfig loadedConfig;
            try
            {
                loadedConfig = ValidateAndLoadConfig(configPath, expectedConfigVersion);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ConfigBackupService: config.plist 加载失败: " + ex);
                var backupPath = BackupCorruptedFile(configPath, now);
                File.Copy(defaultConfigPath, configPath, overwrite: true);
                loadedConfig = new PlistConfig(configPath);
                recovered.Add(new ConfigRecoveryRecord(configPath, backupPath, ex.Message));
            }

            JsonGestureIntentStore loadedStore;
            try
            {
                loadedStore = ValidateAndLoadGestures(gesturesPath, expectedGesturesVersion);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("ConfigBackupService: gestures.wg2 加载失败: " + ex);
                var backupPath = BackupCorruptedFile(gesturesPath, now);
                File.Copy(defaultGesturesPath, gesturesPath, overwrite: true);
                loadedStore = new JsonGestureIntentStore(gesturesPath, expectedGesturesVersion);
                recovered.Add(new ConfigRecoveryRecord(gesturesPath, backupPath, ex.Message));
            }

            return new FailSafeLoadResult(loadedConfig, loadedStore, recovered);
        }

        /// <summary>
        /// 格式化配置损坏自动备份后的提示文案。
        /// </summary>
        public static string FormatRecoveryMessage(FailSafeLoadResult result)
        {
            if (result == null || !result.HadRecovery)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            sb.AppendLine("检测到配置文件损坏或版本不兼容，WGestures 已为您恢复默认配置。");
            sb.AppendLine("原配置文件已自动备份，不会丢失：");
            sb.AppendLine();

            foreach (var item in result.RecoveredFiles)
            {
                var fileName = Path.GetFileName(item.OriginalPath);
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "• {0}", fileName));
                if (!string.IsNullOrEmpty(item.BackupPath))
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  备份路径: {0}", item.BackupPath));
                }
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 将当前 user-data 下的 config.plist 与 gestures.wg2 导出为标准 ZIP 压缩包。
        /// </summary>
        public static void ExportZipBackup(string zipOutputPath)
        {
            ExportZipBackup(AppSettings.ConfigFilePath, AppSettings.GesturesFilePath, zipOutputPath);
        }

        /// <summary>
        /// 将指定的 config.plist 与 gestures.wg2 打包导出为标准 ZIP 压缩包。
        /// </summary>
        public static void ExportZipBackup(string configPath, string gesturesPath, string zipOutputPath)
        {
            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            {
                throw new FileNotFoundException("未找到配置文件 config.plist。", configPath);
            }

            if (string.IsNullOrWhiteSpace(gesturesPath) || !File.Exists(gesturesPath))
            {
                throw new FileNotFoundException("未找到手势文件 gestures.wg2。", gesturesPath);
            }

            if (string.IsNullOrWhiteSpace(zipOutputPath))
            {
                throw new ArgumentException("导出路径不能为空。", nameof(zipOutputPath));
            }

            EnsureParentDirectory(zipOutputPath);

            var tempZipPath = zipOutputPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    archive.CreateEntryFromFile(configPath, ConfigFileName, CompressionLevel.Optimal);
                    archive.CreateEntryFromFile(gesturesPath, GesturesFileName, CompressionLevel.Optimal);
                }

                if (File.Exists(zipOutputPath))
                {
                    File.Delete(zipOutputPath);
                }

                File.Move(tempZipPath, zipOutputPath);
            }
            catch
            {
                TryDeleteFile(tempZipPath);
                throw;
            }
        }

        /// <summary>
        /// 校验并从标准 ZIP 备份文件恢复配置与手势；恢复前自动备份现有配置。
        /// 若 ZIP 损坏、缺文件或内容不兼容，不会修改现有配置。
        /// </summary>
        public static ZipRestoreResult RestoreFromZipBackup(
            string zipFilePath,
            string targetConfigPath,
            string targetGesturesPath,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            DateTime? timestamp = null)
        {
            if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
            {
                throw new FileNotFoundException("未找到指定的备份压缩包。", zipFilePath);
            }

            var stagingDir = Path.Combine(Path.GetTempPath(), "wgestures_restore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);

            try
            {
                var stagedConfigPath = Path.Combine(stagingDir, ConfigFileName);
                var stagedGesturesPath = Path.Combine(stagingDir, GesturesFileName);

                try
                {
                    using (var archive = ZipFile.OpenRead(zipFilePath))
                    {
                        var configEntry = FindBackupEntry(archive, ConfigFileName);
                        var gesturesEntry = FindBackupEntry(archive, GesturesFileName);

                        if (configEntry == null || gesturesEntry == null)
                        {
                            throw new InvalidDataException("备份压缩包缺少 config.plist 或 gestures.wg2 文件。");
                        }

                        configEntry.ExtractToFile(stagedConfigPath, overwrite: true);
                        gesturesEntry.ExtractToFile(stagedGesturesPath, overwrite: true);
                    }
                }
                catch (InvalidDataException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("无法读取备份压缩包，文件可能已损坏。", ex);
                }

                // 严格校验暂存文件中的 config.plist 与 gestures.wg2，全部通过后才动用现网文件
                try
                {
                    ValidateAndLoadConfig(stagedConfigPath, expectedConfigVersion);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("备份中的 config.plist 无效或版本不兼容：" + ex.Message, ex);
                }

                try
                {
                    ValidateAndLoadGestures(stagedGesturesPath, expectedGesturesVersion);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("备份中的 gestures.wg2 无效或版本不兼容：" + ex.Message, ex);
                }

                var now = timestamp ?? DateTime.Now;
                var prevConfigBackup = BackupCorruptedFile(targetConfigPath, now);
                var prevGesturesBackup = BackupCorruptedFile(targetGesturesPath, now);

                EnsureParentDirectory(targetConfigPath);
                EnsureParentDirectory(targetGesturesPath);

                File.Copy(stagedConfigPath, targetConfigPath, overwrite: true);
                File.Copy(stagedGesturesPath, targetGesturesPath, overwrite: true);

                var restoredConfig = new PlistConfig(targetConfigPath);
                var restoredStore = new JsonGestureIntentStore(targetGesturesPath, expectedGesturesVersion);

                return new ZipRestoreResult(restoredConfig, restoredStore, prevConfigBackup, prevGesturesBackup);
            }
            finally
            {
                TryDeleteDirectory(stagingDir);
            }
        }

        private static PlistConfig ValidateAndLoadConfig(string configPath, string expectedVersion)
        {
            var cfg = new PlistConfig(configPath);
            if (!string.Equals(cfg.FileVersion, expectedVersion, StringComparison.Ordinal))
            {
                throw new InvalidDataException(string.Format(
                    CultureInfo.InvariantCulture,
                    "config.plist 版本不兼容（期望 {0}，实际 {1}）。",
                    expectedVersion,
                    cfg.FileVersion ?? "<null>"));
            }

            return cfg;
        }

        private static JsonGestureIntentStore ValidateAndLoadGestures(string gesturesPath, string expectedVersion)
        {
            var store = new JsonGestureIntentStore(gesturesPath, expectedVersion);
            if (!string.Equals(store.FileVersion, expectedVersion, StringComparison.Ordinal))
            {
                throw new InvalidDataException(string.Format(
                    CultureInfo.InvariantCulture,
                    "gestures.wg2 版本不兼容（期望 {0}，实际 {1}）。",
                    expectedVersion,
                    store.FileVersion ?? "<null>"));
            }

            if (store.GlobalApp == null || store.Apps == null)
            {
                throw new InvalidDataException("gestures.wg2 内容不完整，缺少必要字段。");
            }

            return store;
        }

        private static ZipArchiveEntry FindBackupEntry(ZipArchive archive, string targetFileName)
        {
            var candidates = archive.Entries
                .Where(e =>
                    !string.IsNullOrEmpty(e.Name) &&
                    !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.StartsWith("__MACOSX\\", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Name, targetFileName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            var rootMatch = candidates.FirstOrDefault(e =>
                string.Equals(e.FullName.TrimStart('/', '\\'), targetFileName, StringComparison.OrdinalIgnoreCase));

            return rootMatch ?? candidates[0];
        }

        private static void EnsureParentDirectory(string filePath)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // ignore cleanup errors
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch
            {
                // ignore cleanup errors
            }
        }
    }
}
