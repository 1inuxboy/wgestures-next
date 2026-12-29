// WGestures Next — Modified/Added 2026-12-29: Transactional ZIP backup/restore, schema validation, and lock-safe fail-safe loading.
// Licensed under GNU GPL v2.0 (see LICENSE).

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
    internal sealed class ConfigAccessException : IOException
    {
        public string FilePath { get; }

        public ConfigAccessException(string filePath, string message, Exception innerException)
            : base(message, innerException)
        {
            FilePath = filePath;
        }
    }

    internal sealed class ZipRestoreException : Exception
    {
        public string Phase { get; }
        public bool DiskModified { get; }
        public bool RollbackAttempted { get; }
        public bool RollbackSucceeded { get; }
        public string PreviousConfigBackupPath { get; }
        public string PreviousGesturesBackupPath { get; }

        public ZipRestoreException(
            string phase,
            string message,
            bool diskModified,
            bool rollbackAttempted,
            bool rollbackSucceeded,
            string previousConfigBackupPath,
            string previousGesturesBackupPath,
            Exception innerException = null)
            : base(message, innerException)
        {
            Phase = phase;
            DiskModified = diskModified;
            RollbackAttempted = rollbackAttempted;
            RollbackSucceeded = rollbackSucceeded;
            PreviousConfigBackupPath = previousConfigBackupPath;
            PreviousGesturesBackupPath = previousGesturesBackupPath;
        }

        public string FormatUserMessage()
        {
            var sb = new StringBuilder();
            if (string.Equals(Phase, "refresh", StringComparison.Ordinal))
            {
                sb.AppendLine("配置已成功恢复，但界面刷新时发生异常，请关闭并重新打开设置窗口。");
            }
            else if (!DiskModified)
            {
                sb.AppendLine("从备份恢复失败，原配置未被修改。");
            }
            else if (RollbackAttempted && RollbackSucceeded)
            {
                sb.AppendLine("从备份恢复失败，已自动回滚到恢复前的配置。");
            }
            else
            {
                sb.AppendLine("从备份恢复失败，且自动回滚未完全成功，请检查下方自动备份文件并手动还原。");
            }

            sb.AppendLine("原因：" + Message);

            if (!string.IsNullOrEmpty(PreviousConfigBackupPath) || !string.IsNullOrEmpty(PreviousGesturesBackupPath))
            {
                sb.AppendLine();
                sb.AppendLine("恢复前已自动备份原配置：");
                if (!string.IsNullOrEmpty(PreviousConfigBackupPath))
                {
                    sb.AppendLine("• " + PreviousConfigBackupPath);
                }
                if (!string.IsNullOrEmpty(PreviousGesturesBackupPath))
                {
                    sb.AppendLine("• " + PreviousGesturesBackupPath);
                }
            }

            return sb.ToString().TrimEnd();
        }
    }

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
        public bool ConfigOriginallyExisted { get; }
        public bool GesturesOriginallyExisted { get; }

        public ZipRestoreResult(
            PlistConfig config,
            JsonGestureIntentStore intentStore,
            string previousConfigBackupPath,
            string previousGesturesBackupPath,
            bool configOriginallyExisted = true,
            bool gesturesOriginallyExisted = true)
        {
            Config = config;
            IntentStore = intentStore;
            PreviousConfigBackupPath = previousConfigBackupPath;
            PreviousGesturesBackupPath = previousGesturesBackupPath;
            ConfigOriginallyExisted = configOriginallyExisted;
            GesturesOriginallyExisted = gesturesOriginallyExisted;
        }
    }

    /// <summary>
    /// 负责配置文件损坏前安全归档备份，以及 user-data 的标准 ZIP 导出与事务化校验恢复。
    /// </summary>
    internal static class ConfigBackupService
    {
        public const string ConfigFileName = "config.plist";
        public const string GesturesFileName = "gestures.wg2";
        public const string BackupTimestampFormat = "yyyyMMdd-HHmmss";
        public const long MaxExtractedEntryBytes = 10L * 1024 * 1024; // 10 MB per file

        public const int MinTriggerButtonMask = 0;
        public const int MaxTriggerButtonMask = 255;
        public const int MinInitialValidMove = 0;
        public const int MaxInitialValidMove = 500;
        public const int MinStayTimeoutMillis = 20;
        public const int MaxStayTimeoutMillis = 10000;

        private const int HResultFileExists = unchecked((int)0x80070050);
        private const int HResultAlreadyExists = unchecked((int)0x800700B7);
        private const int HResultSharingViolation = unchecked((int)0x80070020);
        private const int HResultLockViolation = unchecked((int)0x80070021);
        private const int HResultAccessDenied = unchecked((int)0x80070005);

        private static readonly string[] BoolConfigKeys =
        {
            ConfigKeys.AutoStart,
            ConfigKeys.AutoCheckForUpdate,
            ConfigKeys.IsFirstRun,
            ConfigKeys.Is360EverDected,
            ConfigKeys.TrayIconVisible,
            ConfigKeys.PathTrackerStayTimeout,
            ConfigKeys.PathTrackerInitialStayTimeout,
            ConfigKeys.PathTrackerPreferCursorWindow,
            ConfigKeys.PathTrackerDisableInFullScreen,
            ConfigKeys.GestureViewShowPath,
            ConfigKeys.GestureViewShowCommandName,
            ConfigKeys.GestureViewFadeOut,
            ConfigKeys.GestureParserEnableHotCorners,
            ConfigKeys.GestureParserEnable8DirGesture,
            ConfigKeys.GestureParserEnableRubEdges,
            ConfigKeys.EnableWindowsKeyGesturing,
            ConfigKeys.ShowElevatedWindowHint
        };

        private static readonly string[] ColorConfigKeys =
        {
            ConfigKeys.GestureViewMainPathColor,
            ConfigKeys.GestureViewMiddleBtnMainColor,
            ConfigKeys.GestureViewAlternativePathColor,
            ConfigKeys.GestureViewXBtnPathColor
        };

        /// <summary>
        /// 将指定文件安全归档备份为 &lt;原文件名&gt;.bak.&lt;yyyyMMdd-HHmmss&gt;，不会覆盖已有备份。
        /// 仅在目标重名冲突时递增后缀重试，其他 I/O 异常直接上抛。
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

            for (var suffix = 0; suffix < 10000; suffix++)
            {
                var candidate = suffix == 0
                    ? baseBackupPath
                    : baseBackupPath + "." + suffix.ToString(CultureInfo.InvariantCulture);
                try
                {
                    File.Copy(filePath, candidate, overwrite: false);
                    return candidate;
                }
                catch (IOException ex) when (IsFileAlreadyExistsException(ex, candidate))
                {
                    // Retry with next numeric suffix on name collision only.
                }
            }

            throw new IOException("无法为配置文件生成唯一的备份文件名：" + filePath);
        }

        /// <summary>
        /// 安全加载 config.plist 与 gestures.wg2。
        /// 区分文件占用/权限异常（保留原件并抛出 ConfigAccessException）与真正解析/校验损坏（先备份再回退默认）。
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
            catch (Exception ex) when (IsFileLockOrPermissionException(ex))
            {
                throw new ConfigAccessException(
                    configPath,
                    string.Format(CultureInfo.InvariantCulture, "无法访问配置文件 {0}（文件可能被其他程序占用或权限不足），已保留原文件未作修改：{1}", Path.GetFileName(configPath), ex.Message),
                    ex);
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
            catch (Exception ex) when (IsFileLockOrPermissionException(ex))
            {
                throw new ConfigAccessException(
                    gesturesPath,
                    string.Format(CultureInfo.InvariantCulture, "无法访问手势文件 {0}（文件可能被其他程序占用或权限不足），已保留原文件未作修改：{1}", Path.GetFileName(gesturesPath), ex.Message),
                    ex);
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
        /// 禁止导出到活动配置目录内部，覆盖已有文件时使用 File.Replace 避免丢旧包窗口。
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

            var fullZipOutput = Path.GetFullPath(zipOutputPath);
            var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath));
            var gesturesDir = Path.GetDirectoryName(Path.GetFullPath(gesturesPath));

            if (IsPathInDirectory(fullZipOutput, configDir) || IsPathInDirectory(fullZipOutput, gesturesDir))
            {
                throw new InvalidOperationException("不能将备份压缩包直接导出到活动配置目录（user-data）中，请选择其他目录。");
            }

            EnsureParentDirectory(fullZipOutput);

            var tempZipPath = fullZipOutput + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    archive.CreateEntryFromFile(configPath, ConfigFileName, CompressionLevel.Optimal);
                    archive.CreateEntryFromFile(gesturesPath, GesturesFileName, CompressionLevel.Optimal);
                }

                AtomicReplaceOrMove(tempZipPath, fullZipOutput);
            }
            catch
            {
                TryDeleteFile(tempZipPath);
                throw;
            }
        }

        /// <summary>
        /// 仅校验 ZIP 备份文件是否合法（不修改任何活动配置文件）。
        /// </summary>
        public static void ValidateZipBackup(
            string zipFilePath,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            long maxEntryBytes = MaxExtractedEntryBytes)
        {
            if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
            {
                throw new FileNotFoundException("未找到指定的备份压缩包。", zipFilePath);
            }

            var stagingDir = Path.Combine(Path.GetTempPath(), "wgestures_validate_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);
            try
            {
                ExtractAndValidateZipToDirectory(zipFilePath, stagingDir, expectedConfigVersion, expectedGesturesVersion, maxEntryBytes);
            }
            finally
            {
                TryDeleteDirectory(stagingDir);
            }
        }

        /// <summary>
        /// 校验并事务化地从标准 ZIP 备份文件恢复配置与手势；恢复前自动备份现有配置。
        /// 若替换任一文件失败，自动回滚已替换文件，并在 ZipRestoreException 中精确反馈回滚状态与备份路径。
        /// </summary>
        public static ZipRestoreResult RestoreFromZipBackup(
            string zipFilePath,
            string targetConfigPath,
            string targetGesturesPath,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            DateTime? timestamp = null,
            long maxEntryBytes = MaxExtractedEntryBytes,
            bool useTempRollbackBackups = false)
        {
            if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
            {
                throw new FileNotFoundException("未找到指定的备份压缩包。", zipFilePath);
            }

            var stagingDir = Path.Combine(Path.GetTempPath(), "wgestures_restore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);

            string sameVolumeConfigTemp = null;
            string sameVolumeGesturesTemp = null;
            string prevConfigBackup = null;
            string prevGesturesBackup = null;
            var configReplaced = false;
            var gesturesReplaced = false;

            try
            {
                string stagedConfigPath;
                string stagedGesturesPath;
                try
                {
                    ExtractAndValidateZipToDirectory(
                        zipFilePath,
                        stagingDir,
                        expectedConfigVersion,
                        expectedGesturesVersion,
                        maxEntryBytes,
                        out stagedConfigPath,
                        out stagedGesturesPath);
                }
                catch (Exception ex)
                {
                    throw new ZipRestoreException(
                        "validation",
                        ex.Message,
                        diskModified: false,
                        rollbackAttempted: false,
                        rollbackSucceeded: true,
                        previousConfigBackupPath: null,
                        previousGesturesBackupPath: null,
                        innerException: ex);
                }

                EnsureParentDirectory(targetConfigPath);
                EnsureParentDirectory(targetGesturesPath);

                var now = timestamp ?? DateTime.Now;
                var token = Guid.NewGuid().ToString("N");
                sameVolumeConfigTemp = targetConfigPath + ".restore.tmp." + token;
                sameVolumeGesturesTemp = targetGesturesPath + ".restore.tmp." + token;
                var configOriginallyExisted = File.Exists(targetConfigPath);
                var gesturesOriginallyExisted = File.Exists(targetGesturesPath);

                try
                {
                    File.Copy(stagedConfigPath, sameVolumeConfigTemp, overwrite: false);
                    File.Copy(stagedGesturesPath, sameVolumeGesturesTemp, overwrite: false);

                    if (configOriginallyExisted)
                    {
                        prevConfigBackup = useTempRollbackBackups
                            ? CopyToTempRollbackFile(targetConfigPath, token)
                            : BackupCorruptedFile(targetConfigPath, now);
                    }
                    if (gesturesOriginallyExisted)
                    {
                        prevGesturesBackup = useTempRollbackBackups
                            ? CopyToTempRollbackFile(targetGesturesPath, token)
                            : BackupCorruptedFile(targetGesturesPath, now);
                    }
                }
                catch (Exception ex)
                {
                    throw new ZipRestoreException(
                        "replace",
                        "准备恢复临时文件或备份原配置失败：" + ex.Message,
                        diskModified: false,
                        rollbackAttempted: false,
                        rollbackSucceeded: true,
                        previousConfigBackupPath: prevConfigBackup,
                        previousGesturesBackupPath: prevGesturesBackup,
                        innerException: ex);
                }

                try
                {
                    AtomicReplaceOrMove(sameVolumeConfigTemp, targetConfigPath);
                    sameVolumeConfigTemp = null;
                    configReplaced = true;

                    AtomicReplaceOrMove(sameVolumeGesturesTemp, targetGesturesPath);
                    sameVolumeGesturesTemp = null;
                    gesturesReplaced = true;

                    var restoredConfig = ValidateAndLoadConfig(targetConfigPath, expectedConfigVersion);
                    var restoredStore = ValidateAndLoadGestures(targetGesturesPath, expectedGesturesVersion);

                    return new ZipRestoreResult(
                        restoredConfig,
                        restoredStore,
                        prevConfigBackup,
                        prevGesturesBackup,
                        configOriginallyExisted,
                        gesturesOriginallyExisted);
                }
                catch (Exception ex)
                {
                    var diskModified = configReplaced || gesturesReplaced;
                    var rollbackSucceeded = true;
                    string rollbackError = null;

                    if (diskModified)
                    {
                        rollbackSucceeded = TryRollbackFiles(
                            configReplaced ? targetConfigPath : null,
                            configOriginallyExisted,
                            prevConfigBackup,
                            gesturesReplaced ? targetGesturesPath : null,
                            gesturesOriginallyExisted,
                            prevGesturesBackup,
                            out rollbackError);

                        if (useTempRollbackBackups && rollbackSucceeded)
                        {
                            TryDeleteFile(prevConfigBackup);
                            TryDeleteFile(prevGesturesBackup);
                        }
                    }

                    var detail = ex.Message;
                    if (!rollbackSucceeded && !string.IsNullOrEmpty(rollbackError))
                    {
                        detail += "；回滚失败：" + rollbackError;
                    }

                    throw new ZipRestoreException(
                        "replace",
                        detail,
                        diskModified: diskModified,
                        rollbackAttempted: diskModified,
                        rollbackSucceeded: rollbackSucceeded,
                        previousConfigBackupPath: prevConfigBackup,
                        previousGesturesBackupPath: prevGesturesBackup,
                        innerException: ex);
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(sameVolumeConfigTemp)) TryDeleteFile(sameVolumeConfigTemp);
                if (!string.IsNullOrEmpty(sameVolumeGesturesTemp)) TryDeleteFile(sameVolumeGesturesTemp);
                TryDeleteDirectory(stagingDir);
            }
        }

        private static string CopyToTempRollbackFile(string filePath, string token)
        {
            var rollbackCopy = filePath + ".rollback.bak." + token;
            File.Copy(filePath, rollbackCopy, overwrite: false);
            return rollbackCopy;
        }

        internal static string CreateInMemoryBackupFile(
            string targetFilePath,
            Dictionary<string, object> configEntries,
            JsonGestureIntentStore intentSnapshot,
            DateTime? timestamp = null)
        {
            if (string.IsNullOrWhiteSpace(targetFilePath))
            {
                throw new ArgumentException("目标文件路径不能为空。", nameof(targetFilePath));
            }

            if (configEntries == null && intentSnapshot == null)
            {
                return null;
            }

            EnsureParentDirectory(targetFilePath);

            var directory = Path.GetDirectoryName(targetFilePath);
            var fileName = Path.GetFileName(targetFilePath);
            var stamp = (timestamp ?? DateTime.Now).ToString(BackupTimestampFormat, CultureInfo.InvariantCulture);
            var baseBackupPath = Path.Combine(directory ?? string.Empty, fileName + ".bak." + stamp);

            var tempPath = targetFilePath + ".mem.tmp." + Guid.NewGuid().ToString("N");
            try
            {
                if (configEntries != null)
                {
                    var tempCfg = new PlistConfig { PlistPath = tempPath };
                    tempCfg.RestoreEntries(configEntries);
                    tempCfg.Save();
                }
                else
                {
                    intentSnapshot.SaveTo(tempPath);
                }

                for (var suffix = 0; suffix < 10000; suffix++)
                {
                    var candidate = suffix == 0
                        ? baseBackupPath
                        : baseBackupPath + "." + suffix.ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        File.Copy(tempPath, candidate, overwrite: false);
                        return candidate;
                    }
                    catch (IOException ex) when (IsFileAlreadyExistsException(ex, candidate))
                    {
                        // Retry with next numeric suffix on name collision only.
                    }
                }

                throw new IOException("无法为内存快照生成唯一的备份文件名：" + targetFilePath);
            }
            finally
            {
                TryDeleteFile(tempPath);
            }
        }

        internal static void SafeDeleteFile(string path)
        {
            TryDeleteFile(path);
        }

        internal static bool TryRollbackFiles(
            string targetConfigPath,
            bool configOriginallyExisted,
            string prevConfigBackupPath,
            string targetGesturesPath,
            bool gesturesOriginallyExisted,
            string prevGesturesBackupPath,
            out string errorMessage)
        {
            errorMessage = null;
            var errors = new List<string>();

            if (!string.IsNullOrEmpty(targetConfigPath))
            {
                RollbackSingleTarget("config.plist", targetConfigPath, configOriginallyExisted, prevConfigBackupPath, errors);
            }

            if (!string.IsNullOrEmpty(targetGesturesPath))
            {
                RollbackSingleTarget("gestures.wg2", targetGesturesPath, gesturesOriginallyExisted, prevGesturesBackupPath, errors);
            }

            if (errors.Count > 0)
            {
                errorMessage = string.Join("; ", errors);
                return false;
            }

            return true;
        }

        private static void RollbackSingleTarget(
            string label,
            string targetPath,
            bool originallyExisted,
            string prevBackupPath,
            List<string> errors)
        {
            if (!originallyExisted)
            {
                try
                {
                    if (File.Exists(targetPath))
                    {
                        File.Delete(targetPath);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(label + " (清理新建文件失败): " + ex.Message);
                }
                return;
            }

            if (string.IsNullOrEmpty(prevBackupPath) || !File.Exists(prevBackupPath))
            {
                errors.Add(label + ": 缺少必需的原备份文件，无法回滚");
                return;
            }

            try
            {
                RestoreSingleFileFromBackup(prevBackupPath, targetPath);
            }
            catch (Exception ex)
            {
                errors.Add(label + ": " + ex.Message);
            }
        }

        private static void RestoreSingleFileFromBackup(string backupPath, string targetPath)
        {
            var rollbackTemp = targetPath + ".rollback.tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(backupPath, rollbackTemp, overwrite: false);
                AtomicReplaceOrMove(rollbackTemp, targetPath);
            }
            catch
            {
                TryDeleteFile(rollbackTemp);
                throw;
            }
        }

        private static void ExtractAndValidateZipToDirectory(
            string zipFilePath,
            string stagingDir,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            long maxEntryBytes)
        {
            string _;
            string __;
            ExtractAndValidateZipToDirectory(zipFilePath, stagingDir, expectedConfigVersion, expectedGesturesVersion, maxEntryBytes, out _, out __);
        }

        private static void ExtractAndValidateZipToDirectory(
            string zipFilePath,
            string stagingDir,
            string expectedConfigVersion,
            string expectedGesturesVersion,
            long maxEntryBytes,
            out string stagedConfigPath,
            out string stagedGesturesPath)
        {
            stagedConfigPath = Path.Combine(stagingDir, ConfigFileName);
            stagedGesturesPath = Path.Combine(stagingDir, GesturesFileName);

            try
            {
                using (var archive = ZipFile.OpenRead(zipFilePath))
                {
                    ZipArchiveEntry configEntry;
                    ZipArchiveEntry gesturesEntry;
                    FindUniqueSameDirectoryPair(archive, out configEntry, out gesturesEntry);

                    ExtractEntryWithSizeLimit(configEntry, stagedConfigPath, maxEntryBytes);
                    ExtractEntryWithSizeLimit(gesturesEntry, stagedGesturesPath, maxEntryBytes);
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
        }

        internal static PlistConfig ValidateAndLoadConfig(string configPath, string expectedVersion)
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

            ValidateConfigSchema(cfg);
            return cfg;
        }

        internal static void ValidateConfigSchema(PlistConfig cfg)
        {
            if (cfg == null)
            {
                throw new InvalidDataException("config.plist 为空。");
            }

            // Required keys consumed directly by startup/settings paths
            if (!cfg.IsSet(ConfigKeys.AutoStart))
            {
                throw new InvalidDataException("config.plist 缺少必需键 AutoStart。");
            }

            // Validate boolean keys when present
            foreach (var key in BoolConfigKeys)
            {
                if (!cfg.IsSet(key)) continue;
                try
                {
                    cfg.Get<bool>(key);
                }
                catch (InvalidCastException)
                {
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture, "config.plist 键 {0} 必须是布尔值。", key));
                }
            }

            // Validate integer range keys when present (aligned with UI NumericUpDown & trigger-button bounds)
            ValidateIntKeyRange(cfg, ConfigKeys.PathTrackerTriggerButton, MinTriggerButtonMask, MaxTriggerButtonMask);
            ValidateIntKeyRange(cfg, ConfigKeys.PathTrackerInitialValidMove, MinInitialValidMove, MaxInitialValidMove);
            ValidateIntKeyRange(cfg, ConfigKeys.PathTrackerStayTimeoutMillis, MinStayTimeoutMillis, MaxStayTimeoutMillis);
            ValidateIntKeyRange(cfg, ConfigKeys.PathTrackerInitialStayTimoutMillis, MinStayTimeoutMillis, MaxStayTimeoutMillis);

            foreach (var colorKey in ColorConfigKeys)
            {
                if (!cfg.IsSet(colorKey)) continue;
                try
                {
                    cfg.Get<int>(colorKey);
                }
                catch (InvalidCastException)
                {
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture, "config.plist 键 {0} 必须是整数颜色值。", colorKey));
                }
            }

            if (cfg.IsSet(ConfigKeys.PauseResumeHotKey))
            {
                try
                {
                    var bytes = cfg.Get<byte[]>(ConfigKeys.PauseResumeHotKey);
                    if (bytes == null || (bytes.Length != 0 && bytes.Length != 8))
                    {
                        throw new InvalidDataException("config.plist 键 PauseResumeHotKey 格式无效。");
                    }
                }
                catch (InvalidCastException)
                {
                    throw new InvalidDataException("config.plist 键 PauseResumeHotKey 必须是二进制数据。");
                }
            }
        }

        private static void ValidateIntKeyRange(PlistConfig cfg, string key, int min, int max)
        {
            if (!cfg.IsSet(key)) return;

            int val;
            try
            {
                val = cfg.Get<int>(key);
            }
            catch (InvalidCastException)
            {
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture, "config.plist 键 {0} 必须是整数。", key));
            }

            if (val < min || val > max)
            {
                throw new InvalidDataException(string.Format(
                    CultureInfo.InvariantCulture,
                    "config.plist 键 {0} 的值 {1} 超出允许范围 [{2}, {3}]。",
                    key, val, min, max));
            }
        }

        internal static JsonGestureIntentStore ValidateAndLoadGestures(string gesturesPath, string expectedVersion)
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

        private static void FindUniqueSameDirectoryPair(
            ZipArchive archive,
            out ZipArchiveEntry configEntry,
            out ZipArchiveEntry gesturesEntry)
        {
            var configEntries = archive.Entries
                .Where(e => IsCandidateEntry(e, ConfigFileName))
                .ToList();

            var gesturesEntries = archive.Entries
                .Where(e => IsCandidateEntry(e, GesturesFileName))
                .ToList();

            if (configEntries.Count == 0 || gesturesEntries.Count == 0)
            {
                throw new InvalidDataException("备份压缩包缺少 config.plist 或 gestures.wg2 文件。");
            }

            if (configEntries.Count > 1 || gesturesEntries.Count > 1)
            {
                throw new InvalidDataException("备份压缩包包含多个 config.plist 或 gestures.wg2 文件，无法唯一确定恢复目标。");
            }

            var cfg = configEntries[0];
            var ges = gesturesEntries[0];

            var cfgDir = NormalizeArchiveDirectory(cfg.FullName);
            var gesDir = NormalizeArchiveDirectory(ges.FullName);
            if (!string.Equals(cfgDir, gesDir, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("备份压缩包中的 config.plist 与 gestures.wg2 不在同一目录，拒绝恢复。");
            }

            configEntry = cfg;
            gesturesEntry = ges;
        }

        private static bool IsCandidateEntry(ZipArchiveEntry entry, string targetFileName)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Name)) return false;

            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.Equals(entry.Name, targetFileName, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeArchiveDirectory(string fullName)
        {
            var normalized = (fullName ?? string.Empty).Replace('\\', '/').TrimStart('/');
            var lastSlash = normalized.LastIndexOf('/');
            return lastSlash < 0 ? string.Empty : normalized.Substring(0, lastSlash);
        }

        private static void ExtractEntryWithSizeLimit(ZipArchiveEntry entry, string destinationPath, long maxBytes)
        {
            if (maxBytes <= 0) maxBytes = MaxExtractedEntryBytes;

            using (var input = entry.Open())
            using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long totalWritten = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalWritten += read;
                    if (totalWritten > maxBytes)
                    {
                        throw new InvalidDataException(string.Format(
                            CultureInfo.InvariantCulture,
                            "备份文件 {0} 解压后体积超过安全上限（{1} 字节）。",
                            entry.Name,
                            maxBytes));
                    }

                    output.Write(buffer, 0, read);
                }
            }
        }

        private static void AtomicReplaceOrMove(string sourceTempPath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                File.Replace(sourceTempPath, destinationPath, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(sourceTempPath, destinationPath);
            }
        }

        private static bool IsFileAlreadyExistsException(IOException ex, string path)
        {
            if (ex == null) return false;
            var hr = ex.HResult;
            return hr == HResultFileExists || hr == HResultAlreadyExists || File.Exists(path);
        }

        internal static bool IsFileLockOrPermissionException(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is UnauthorizedAccessException)
                {
                    return true;
                }

                var ioEx = current as IOException;
                if (ioEx != null)
                {
                    var hr = ioEx.HResult;
                    if (hr == HResultSharingViolation || hr == HResultLockViolation || hr == HResultAccessDenied)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsPathInDirectory(string filePath, string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directoryPath))
            {
                return false;
            }

            var normalizedFile = Path.GetFullPath(filePath);
            var normalizedDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            return normalizedFile.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase);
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
